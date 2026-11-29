using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CAIME
{
    internal sealed class McpServer
    {
        private const int ParseError     = -32700;
        private const int InvalidRequest = -32600;
        private const int MethodNotFound = -32601;
        private const int InvalidParams  = -32602;

        private static readonly string[] SupportedProtocolVersions = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };

        private const string Instructions =
            "CAIME edits Total War campaign maps. Each tool is one CAIME command line operation and opens, edits and saves " +
            "the map it is given, so pass the full path of the map's .hex file as 'map'. Hexes are written as 'x,y', the X and Y " +
            "the editor's status bar shows. To change many hexes or run several edits, use 'batch' so the map is loaded and " +
            "saved once. 'query' with json set describes a map's layers, swatches and hexes; use it to find swatch names " +
            "before painting.";

        private readonly TextReader _input;
        private readonly TextWriter _output;
        private readonly IReadOnlyList<McpTool> _tools;
        private readonly object _outputLock = new object();
        private readonly object _callsLock  = new object();
        private readonly HashSet<string> _inFlight  = new HashSet<string>();
        private readonly HashSet<string> _cancelled = new HashSet<string>();

        public McpServer(TextReader input, TextWriter output, IReadOnlyList<McpTool> tools)
        {
            _input  = input;
            _output = output;
            _tools  = tools;
        }

        public static string HelpText(string exe)
        {
            return $"{exe} mcp - run CAIME as a Model Context Protocol (MCP) server.\n\n" +
                   "USAGE:\n" +
                   $"  {exe} mcp\n\n" +
                   "Speaks MCP over standard input and output, so an MCP client starts it as a local\n" +
                   "server. Every CLI command - create, paint, query, process, validate and the rest - is\n" +
                   "offered as a tool. No window is shown.\n\n" +
                   "EXAMPLE CLIENT CONFIGURATION:\n" +
                   "  { \"mcpServers\": { \"caime\": { \"command\": \"C:\\\\path\\\\to\\\\CAIME.exe\", \"args\": [\"mcp\"] } } }\n";
        }

        public int Run()
        {
            var jobs   = new BlockingCollection<Func<JToken>>();
            var reader = new Thread(() => ReadMessages(jobs)) { IsBackground = true, Name = "mcp-reader" };
            reader.Start();

            foreach (var job in jobs.GetConsumingEnumerable())
            {
                var response = job();
                if (response != null)
                {
                    WriteMessage(response);
                }
            }

            return CliConsole.ExitSuccess;
        }

        public JToken HandleMessage(string text)
        {
            var message = Parse(text, out var parseError);
            return message == null ? parseError : Handle(message);
        }

        private void ReadMessages(BlockingCollection<Func<JToken>> jobs)
        {
            try
            {
                string line;
                while ((line = _input.ReadLine()) != null)
                {
                    if (line.Trim().Length > 0)
                    {
                        Dispatch(line, jobs);
                    }
                }
            }
            finally
            {
                jobs.CompleteAdding();
            }
        }

        private void Dispatch(string line, BlockingCollection<Func<JToken>> jobs)
        {
            var message = Parse(line, out var parseError);
            if (message == null)
            {
                WriteMessage(parseError);
                return;
            }

            if (message is JObject notification && notification.Value<string>("method") == "notifications/cancelled")
            {
                Cancel(notification["params"]?["requestId"]);
                return;
            }

            if (CallsATool(message) == false)
            {
                WriteReply(Handle(message));
                return;
            }

            jobs.Add(CreateToolJob(message));
        }

        private Func<JToken> CreateToolJob(JToken message)
        {
            var key = message is JObject request && request["id"] != null ? KeyOf(request["id"]) : null;
            if (key != null)
            {
                lock (_callsLock)
                {
                    _inFlight.Add(key);
                }
            }

            return () =>
            {
                if (key == null)
                {
                    return Handle(message);
                }

                if (IsCancelled(key))
                {
                    FinishCall(key);
                    return null;
                }

                var response = Handle(message);

                return FinishCall(key) ? null : response;
            };
        }

        private static bool CallsATool(JToken message)
        {
            if (message is JArray batch)
            {
                return batch.Any(CallsATool);
            }

            return message is JObject request && request["id"] != null && request.Value<string>("method") == "tools/call";
        }

        private void Cancel(JToken requestId)
        {
            if (requestId == null)
            {
                return;
            }

            lock (_callsLock)
            {
                var key = KeyOf(requestId);
                if (_inFlight.Contains(key))
                {
                    _cancelled.Add(key);
                }
            }
        }

        private bool IsCancelled(string key)
        {
            lock (_callsLock)
            {
                return _cancelled.Contains(key);
            }
        }

        private bool FinishCall(string key)
        {
            lock (_callsLock)
            {
                _inFlight.Remove(key);
                return _cancelled.Remove(key);
            }
        }

        private static string KeyOf(JToken id)
        {
            return id.ToString(Formatting.None);
        }

        private static JToken Parse(string text, out JObject parseError)
        {
            parseError = null;

            try
            {
                return JToken.Parse(text);
            }
            catch (JsonException)
            {
                parseError = ErrorResponse(null, ParseError, "The message is not valid JSON.");
                return null;
            }
        }

        private JToken Handle(JToken message)
        {
            if (message is JArray batch)
            {
                return HandleBatch(batch);
            }

            return HandleSingle(message);
        }

        private JToken HandleBatch(JArray batch)
        {
            if (batch.Count == 0)
            {
                return ErrorResponse(null, InvalidRequest, "A batch must contain at least one message.");
            }

            var responses = batch.Select(HandleSingle).Where(response => response != null).ToList();
            return responses.Count == 0 ? null : new JArray(responses);
        }

        private JObject HandleSingle(JToken message)
        {
            var request = message as JObject;
            if (request == null || request["method"]?.Type != JTokenType.String)
            {
                return IsResponse(message) ? null : ErrorResponse(null, InvalidRequest, "The message is not a JSON-RPC request.");
            }

            var id = request["id"];
            if (id == null)
            {
                return null;
            }

            var method     = request.Value<string>("method");
            var parameters = request["params"] as JObject;

            try
            {
                switch (method)
                {
                    case "initialize": return SuccessResponse(id, Initialize(parameters));
                    case "ping":       return SuccessResponse(id, new JObject());
                    case "tools/list": return SuccessResponse(id, ListTools());
                    case "tools/call": return CallTool(id, parameters);
                }
            }
            catch (Exception ex)
            {
                return ErrorResponse(id, InvalidParams, ex.Message);
            }

            return ErrorResponse(id, MethodNotFound, $"Method '{method}' is not supported.");
        }

        private void WriteReply(JToken response)
        {
            if (response != null)
            {
                WriteMessage(response);
            }
        }

        private void WriteMessage(JToken message)
        {
            lock (_outputLock)
            {
                _output.WriteLine(message.ToString(Formatting.None));
                _output.Flush();
            }
        }

        private static bool IsResponse(JToken message)
        {
            return message is JObject response && response["method"] == null && (response["result"] != null || response["error"] != null);
        }

        private static JObject Initialize(JObject parameters)
        {
            var requested = parameters?.Value<string>("protocolVersion");
            var version   = SupportedProtocolVersions.Contains(requested) ? requested : SupportedProtocolVersions[0];

            return new JObject
            {
                ["protocolVersion"] = version,
                ["capabilities"]    = new JObject { ["tools"] = new JObject { ["listChanged"] = false } },
                ["serverInfo"]      = new JObject
                {
                    ["name"]    = "caime",
                    ["title"]   = "Campaign Map Toolkit (CAIME)",
                    ["version"] = AppInfo.Version,
                },
                ["instructions"] = Instructions,
            };
        }

        private JObject ListTools()
        {
            return new JObject { ["tools"] = new JArray(_tools.Select(t => t.Describe())) };
        }

        private JObject CallTool(JToken id, JObject parameters)
        {
            var name = parameters?.Value<string>("name");
            var tool = _tools.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
            if (tool == null)
            {
                return ErrorResponse(id, InvalidParams, $"Unknown tool '{name}'.");
            }

            if (tool.TryBuildArguments(parameters["arguments"] as JObject, out var args, out var error) == false)
            {
                return SuccessResponse(id, ToolResult(error, null, true));
            }

            var output = Execute(tool, args, ProgressReporter(parameters));
            var failed = output.ExitCode != CliConsole.ExitSuccess;
            var result = failed
                ? ToolResult(output.Diagnostics, output.Text, true)
                : ToolResult(output.Text, output.Diagnostics, false);

            if (failed == false && args.Contains("--json") && TryParseObject(output.Text, out var structured))
            {
                result["structuredContent"] = structured;
            }

            return SuccessResponse(id, result);
        }

        private Action<string> ProgressReporter(JObject parameters)
        {
            var token = parameters["_meta"]?["progressToken"];
            if (token == null || token.Type == JTokenType.Null)
            {
                return null;
            }

            var step = 0;
            return line => WriteMessage(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["method"]  = "notifications/progress",
                ["params"]  = new JObject
                {
                    ["progressToken"] = token.DeepClone(),
                    ["progress"]      = ++step,
                    ["message"]       = line,
                },
            });
        }

        private static bool TryParseObject(string text, out JObject parsed)
        {
            parsed = null;

            try
            {
                parsed = JToken.Parse(text) as JObject;
            }
            catch (JsonException)
            {
            }

            return parsed != null;
        }

        private sealed class ToolOutput
        {
            public int    ExitCode;
            public string Text;
            public string Diagnostics;
        }

        private static ToolOutput Execute(McpTool tool, string[] args, Action<string> onLine)
        {
            var realOut  = Console.Out;
            var realErr  = Console.Error;
            var text     = new McpLineWriter(onLine);
            var errors   = new McpLineWriter(onLine);
            var exitCode = CliConsole.ExitProcessingError;

            Console.SetOut(text);
            Console.SetError(errors);
            CliConsole.DiagnosticsToStandardError = false;

            try
            {
                exitCode = tool.Run(args);
            }
            catch (Exception ex)
            {
                errors.WriteLine($"error: Unexpected error: {ex.Message}");
            }
            finally
            {
                Console.SetOut(realOut);
                Console.SetError(realErr);
                text.Dispose();
                errors.Dispose();
            }

            return new ToolOutput { ExitCode = exitCode, Text = text.ToString().TrimEnd(), Diagnostics = errors.ToString().TrimEnd() };
        }

        private static JObject ToolResult(string first, string second, bool isError)
        {
            var content = new JArray();

            if (string.IsNullOrEmpty(first) == false)
            {
                content.Add(TextContent(first));
            }

            if (string.IsNullOrEmpty(second) == false)
            {
                content.Add(TextContent(second));
            }

            if (content.Count == 0)
            {
                content.Add(TextContent(isError ? "The command failed without a message." : "Done."));
            }

            return new JObject { ["content"] = content, ["isError"] = isError };
        }

        private static JObject TextContent(string text)
        {
            return new JObject { ["type"] = "text", ["text"] = text };
        }

        private static JObject SuccessResponse(JToken id, JObject result)
        {
            return new JObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };
        }

        private static JObject ErrorResponse(JToken id, int code, string message)
        {
            return new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"]      = id?.DeepClone() ?? JValue.CreateNull(),
                ["error"]   = new JObject { ["code"] = code, ["message"] = message },
            };
        }
    }
}
