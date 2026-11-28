using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
            string line;
            while ((line = _input.ReadLine()) != null)
            {
                if (line.Trim().Length == 0)
                {
                    continue;
                }

                var response = HandleMessage(line);
                if (response != null)
                {
                    _output.WriteLine(response.ToString(Formatting.None));
                    _output.Flush();
                }
            }

            return CliConsole.ExitSuccess;
        }

        public JObject HandleMessage(string text)
        {
            JToken message;
            try
            {
                message = JToken.Parse(text);
            }
            catch (JsonException)
            {
                return ErrorResponse(null, ParseError, "The message is not valid JSON.");
            }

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

            var method = request.Value<string>("method");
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

            var output  = Execute(tool, args);
            var failed  = output.ExitCode != CliConsole.ExitSuccess;
            var result  = failed
                ? ToolResult(output.Diagnostics, output.Text, true)
                : ToolResult(output.Text, output.Diagnostics, false);

            return SuccessResponse(id, result);
        }

        private sealed class ToolOutput
        {
            public int    ExitCode;
            public string Text;
            public string Diagnostics;
        }

        private static ToolOutput Execute(McpTool tool, string[] args)
        {
            var realOut = Console.Out;
            var realErr = Console.Error;
            var text    = new StringWriter();
            var errors  = new StringWriter();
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
