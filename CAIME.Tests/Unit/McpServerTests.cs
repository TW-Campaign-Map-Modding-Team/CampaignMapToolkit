using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CAIME;
using CAIME.Tests.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CAIME.Tests.Unit
{
    [TestClass]
    public class McpServerTests
    {
        private string _dir;
        private McpServer _server;
        private StringWriter _output;

        [TestInitialize]
        public void Setup()
        {
            _dir    = MapHexHarness.CreateTempDir("caime_mcp");
            _output = new StringWriter { NewLine = "\n" };
            _server = new McpServer(new StringReader(string.Empty), _output, McpToolCatalog.Create());
        }

        [TestCleanup]
        public void Cleanup()
        {
            MapHexHarness.DeleteTempDir(_dir);
        }

        [TestMethod]
        public void Initialize_AnswersWithTheRequestedVersionAndTheToolsCapability()
        {
            var response = Send(1, "initialize", new JObject { ["protocolVersion"] = "2025-06-18" });

            Assert.AreEqual("2025-06-18", (string)response["result"]["protocolVersion"]);
            Assert.IsNotNull(response["result"]["capabilities"]["tools"], "The server must advertise tools.");
            Assert.AreEqual("caime", (string)response["result"]["serverInfo"]["name"]);
        }

        [TestMethod]
        public void Initialize_WithAnUnknownVersion_AnswersWithTheLatestItSupports()
        {
            var response = Send(1, "initialize", new JObject { ["protocolVersion"] = "1999-01-01" });

            Assert.AreEqual("2025-11-25", (string)response["result"]["protocolVersion"]);
        }

        [TestMethod]
        public void Notifications_GetNoResponse()
        {
            var response = _server.HandleMessage("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");

            Assert.IsNull(response);
        }

        [TestMethod]
        public void Ping_AnswersWithAnEmptyResult()
        {
            var response = Send(7, "ping");

            Assert.AreEqual(7, (int)response["id"]);
            Assert.AreEqual(0, ((JObject)response["result"]).Count);
        }

        [TestMethod]
        public void UnknownMethod_IsMethodNotFound()
        {
            var response = Send(1, "resources/list");

            Assert.AreEqual(-32601, (int)response["error"]["code"]);
        }

        [TestMethod]
        public void MalformedJson_IsAParseErrorWithANullId()
        {
            var response = (JObject)_server.HandleMessage("{not json");

            Assert.AreEqual(-32700, (int)response["error"]["code"]);
            Assert.AreEqual(JTokenType.Null, response["id"].Type);
        }

        [TestMethod]
        public void ToolsList_OffersEveryCliCommandWithAnObjectSchema()
        {
            var tools = ListTools();

            var names = tools.Select(t => (string)t["name"]).ToList();
            foreach (var expected in new[] { "process", "validate", "create", "paint", "erase", "line", "fill", "pick",
                                             "fill-swatches", "import-layer", "export-layer", "query", "config", "batch" })
            {
                CollectionAssert.Contains(names, expected);
            }

            foreach (var tool in tools)
            {
                Assert.AreEqual("object", (string)tool["inputSchema"]["type"], $"{tool["name"]} schema type");
                Assert.IsFalse(string.IsNullOrWhiteSpace((string)tool["description"]), $"{tool["name"]} description");
            }
        }

        [TestMethod]
        public void ToolsList_DescribesEveryArgument()
        {
            foreach (var tool in ListTools())
            {
                foreach (var property in ((JObject)tool["inputSchema"]["properties"]).Properties())
                {
                    Assert.IsFalse(string.IsNullOrWhiteSpace((string)property.Value["description"]),
                                   $"{tool["name"]}.{property.Name} has no description.");
                }
            }
        }

        [TestMethod]
        public void ToolsList_MapCommandsRequireTheMap()
        {
            var query = ListTools().Single(t => (string)t["name"] == "query");
            var create = ListTools().Single(t => (string)t["name"] == "create");

            CollectionAssert.AreEqual(new[] { "map" }, query["inputSchema"]["required"].Select(t => (string)t).ToArray());
            Assert.IsNull(create["inputSchema"]["required"]);
        }

        [TestMethod]
        public void ToolsList_ArgumentTypesFollowTheOptionKinds()
        {
            var properties = ListTools().Single(t => (string)t["name"] == "query")["inputSchema"]["properties"];

            Assert.AreEqual("string", (string)properties["map"]["type"]);
            Assert.AreEqual("boolean", (string)properties["json"]["type"]);
            Assert.AreEqual("array", (string)properties["hex"]["type"]);
        }

        [TestMethod]
        public void ToolsList_EveryToolStatesWhetherItChangesAnything()
        {
            foreach (var tool in ListTools())
            {
                Assert.IsNotNull(tool["annotations"]?["readOnlyHint"], $"{tool["name"]} readOnlyHint");
                Assert.AreEqual(false, (bool)tool["annotations"]["openWorldHint"], $"{tool["name"]} openWorldHint");
            }
        }

        [TestMethod]
        public void ToolsList_TheToolsThatOnlyReadAreMarkedReadOnly()
        {
            var readOnly = ListTools()
                .Where(t => (bool)t["annotations"]["readOnlyHint"])
                .Select(t => (string)t["name"])
                .OrderBy(n => n)
                .ToArray();

            CollectionAssert.AreEqual(new[] { "pick", "query", "validate" }, readOnly);
        }

        [TestMethod]
        public void ToolsList_TheToolsThatCanReplaceDataAreMarkedDestructive()
        {
            var destructive = ListTools()
                .Where(t => (bool)t["annotations"]["readOnlyHint"] == false && (bool)t["annotations"]["destructiveHint"])
                .Select(t => (string)t["name"])
                .OrderBy(n => n)
                .ToArray();

            CollectionAssert.AreEqual(
                new[] { "batch", "create", "erase", "fill", "import-layer", "line", "paint" },
                destructive);
        }

        [TestMethod]
        public void ToolsList_RequiredArgumentsComeFromTheCommandHelp()
        {
            CollectionAssert.AreEqual(new[] { "map", "file" }, RequiredOf("batch"));
            CollectionAssert.AreEqual(new[] { "map", "layer", "from", "to" }, RequiredOf("line"));
            CollectionAssert.AreEqual(new[] { "map", "dir" }, RequiredOf("export-layer"));
            CollectionAssert.AreEqual(new[] { "map" }, RequiredOf("process"));
            CollectionAssert.AreEqual(new string[0], RequiredOf("create"), "create can also just list templates.");
            CollectionAssert.AreEqual(new string[0], RequiredOf("config"));
        }

        [TestMethod]
        public void ToolsList_ArgumentsThatTakeNamedValuesListThem()
        {
            CollectionAssert.AreEqual(new[] { "image", "binary", "both" }, EnumOf("export-layer", "format"));
            CollectionAssert.Contains(EnumOf("create", "game"), "warhammer3");
            CollectionAssert.Contains(EnumOf("config", "game"), "warhammer3");
            CollectionAssert.Contains(EnumOf("paint", "layer"), "regions");
            CollectionAssert.Contains(EnumOf("fill", "source-layer"), "ground-types");
            CollectionAssert.Contains(EnumOf("import-layer", "as"), "roads");
            CollectionAssert.Contains(EnumOf("fill-swatches", "layer"), "areas-of-interest");
            Assert.IsNull(EnumOf("paint", "swatch"), "Swatch names depend on the map.");
            Assert.IsNull(EnumOf("query", "game"), "On query, game is a switch, not a game name.");
        }

        [TestMethod]
        public void ToolsList_DescriptionsDoNotUseCommandLineSyntax()
        {
            foreach (var tool in ListTools())
            {
                StringAssert.DoesNotMatch((string)tool["description"], new Regex(@"(^|\s)--[a-z]"), $"{tool["name"]} description");
                StringAssert.DoesNotMatch((string)tool["description"], new Regex(@"\.exe"), $"{tool["name"]} description");

                foreach (var property in ((JObject)tool["inputSchema"]["properties"]).Properties())
                {
                    StringAssert.DoesNotMatch((string)property.Value["description"], new Regex(@"(^|\s)--[a-z]"), $"{tool["name"]}.{property.Name}");
                }
            }
        }

        [TestMethod]
        public void ToolsList_ConfigDescriptionListsItsSettings()
        {
            var description = (string)ListTools().Single(t => (string)t["name"] == "config")["description"];

            StringAssert.Contains(description, "assembly-kit-path");
            StringAssert.Contains(description, "positionals");
            StringAssert.Contains(description, "per-game");
        }

        [TestMethod]
        public void ToolsList_BatchDescriptionExplainsTheCommandsFile()
        {
            var description = (string)ListTools().Single(t => (string)t["name"] == "batch")["description"];

            StringAssert.Contains(description, "Every line is checked before any runs");
            StringAssert.Contains(description, "paint layer regions");
        }

        [TestMethod]
        public void ToolsList_ConfigAcceptsPositionals()
        {
            var properties = ListTools().Single(t => (string)t["name"] == "config")["inputSchema"]["properties"];

            Assert.AreEqual("array", (string)properties["positionals"]["type"]);
        }

        [TestMethod]
        public void ParseOptionDescriptions_JoinsContinuationLinesAndSharesThemAcrossAliases()
        {
            var help = "OPTIONS:\n" +
                       "  --map, -m <path>             Path to the map.\n" +
                       "  --info                       First line\n" +
                       "                               second line.\n" +
                       "\n" +
                       "  Free text that is not an option.\n";

            var descriptions = McpToolCatalog.ParseOptionDescriptions(help);

            Assert.AreEqual("Path to the map.", descriptions["--map"]);
            Assert.AreEqual("Path to the map.", descriptions["-m"]);
            Assert.AreEqual("First line second line.", descriptions["--info"]);
            Assert.AreEqual(3, descriptions.Count);
        }

        [TestMethod]
        public void BuildArguments_TurnsEachKindIntoCommandLineArguments()
        {
            var query = FindTool("query");

            var built = query.TryBuildArguments(
                new JObject
                {
                    ["map"]      = "m.hex",
                    ["swatches"] = true,
                    ["info"]     = false,
                    ["layer"]    = new JArray("regions", "climates"),
                    ["hex"]      = "1,2",
                },
                out var args, out var error);

            Assert.IsTrue(built, error);
            CollectionAssert.AreEqual(
                new[] { "--map", "m.hex", "--swatches", "--layer", "regions", "--layer", "climates", "--hex", "1,2" },
                args);
        }

        [TestMethod]
        public void BuildArguments_PutsPositionalsFirstAndWritesNumbersInvariantly()
        {
            var built = FindTool("config").TryBuildArguments(
                new JObject { ["positionals"] = new JArray("set", "hex-spacing=0.1"), ["game"] = "warhammer3" },
                out var args, out var error);

            Assert.IsTrue(built, error);
            CollectionAssert.AreEqual(new[] { "set", "hex-spacing=0.1", "--game", "warhammer3" }, args);

            built = FindTool("create").TryBuildArguments(new JObject { ["width"] = 800, ["height"] = 12.5 }, out args, out error);

            Assert.IsTrue(built, error);
            CollectionAssert.AreEqual(new[] { "--width", "800", "--height", "12.5" }, args);
        }

        [TestMethod]
        public void BuildArguments_RejectsUnknownArgumentsAndWrongTypes()
        {
            var query = FindTool("query");

            Assert.IsFalse(query.TryBuildArguments(new JObject { ["colour"] = "red" }, out _, out var error));
            StringAssert.Contains(error, "colour");

            Assert.IsFalse(query.TryBuildArguments(new JObject { ["json"] = "yes" }, out _, out error));
            StringAssert.Contains(error, "json");

            Assert.IsFalse(query.TryBuildArguments(new JObject { ["map"] = new JArray("a", "b") }, out _, out error));
            StringAssert.Contains(error, "map");

            Assert.IsFalse(query.TryBuildArguments(new JObject { ["hex"] = new JArray(new JObject()) }, out _, out error));
            StringAssert.Contains(error, "hex");
        }

        [TestMethod]
        public void ToolsCall_AnUnknownTool_IsAnInvalidParamsError()
        {
            var response = Call("teleport", new JObject());

            Assert.AreEqual(-32602, (int)response["error"]["code"]);
        }

        [TestMethod]
        public void ToolsCall_InvalidArguments_AreAToolErrorNotAProtocolError()
        {
            var response = Call("query", new JObject { ["colour"] = "red" });

            Assert.IsNull(response["error"]);
            Assert.IsTrue((bool)response["result"]["isError"]);
            StringAssert.Contains(ResultText(response), "colour");
        }

        [TestMethod]
        public void ToolsCall_ACommandFailure_IsAToolErrorCarryingTheCliMessage()
        {
            var response = Call("query", new JObject { ["map"] = Path.Combine(_dir, "missing.hex") });

            Assert.IsTrue((bool)response["result"]["isError"]);
            StringAssert.Contains(ResultText(response), "Map file not found");
        }

        [TestMethod]
        public void ToolsCall_ACommandSuccess_ReturnsItsOutput()
        {
            var response = Call("config", new JObject { ["positionals"] = new JArray("list") });

            Assert.IsFalse((bool)response["result"]["isError"]);
            StringAssert.Contains(ResultText(response), "assembly-kit-path");
        }

        [TestMethod]
        public void ToolsCall_RestoresTheConsoleWriters()
        {
            var stdout = Console.Out;
            var stderr = Console.Error;

            Call("config", new JObject { ["positionals"] = new JArray("list") });

            Assert.AreSame(stdout, Console.Out);
            Assert.AreSame(stderr, Console.Error);
        }

        [TestMethod]
        public void ToolsCall_OnARealMap_ReadsItBack()
        {
            MapHexFile.CreateMapHex(_dir, "map", "warhammer3", "test_campaign", 8, 6, 0x14);

            var response = Call("query", new JObject { ["map"] = Path.Combine(_dir, "map.hex"), ["size"] = true });

            Assert.IsFalse((bool)response["result"]["isError"], ResultText(response));
            StringAssert.Contains(ResultText(response), "8x6");
        }

        [TestMethod]
        public void Run_AnswersEachRequestOnItsOwnLineAndStaysSilentOnNotifications()
        {
            var input = string.Join("\n",
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}",
                "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}",
                string.Empty,
                "{\"jsonrpc\":\"2.0\",\"id\":\"two\",\"method\":\"ping\"}");
            var output = new StringWriter { NewLine = "\n" };

            var exitCode = new McpServer(new StringReader(input), output, McpToolCatalog.Create()).Run();

            Assert.AreEqual(0, exitCode);
            var lines = output.ToString().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual(2, lines.Length);
            Assert.AreEqual(1, (int)JObject.Parse(lines[0])["id"]);
            Assert.AreEqual("two", (string)JObject.Parse(lines[1])["id"]);
        }

        [TestMethod]
        public void Batch_AnswersEveryRequestInOneArrayAndSkipsNotifications()
        {
            var batch = new JArray(
                new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "ping" },
                new JObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" },
                new JObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "ping" });

            var response = (JArray)_server.HandleMessage(batch.ToString(Formatting.None));

            CollectionAssert.AreEqual(new[] { 1, 2 }, response.Select(r => (int)r["id"]).ToArray());
        }

        [TestMethod]
        public void Batch_OfOnlyNotifications_GetsNoResponse()
        {
            var batch = new JArray(new JObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });

            Assert.IsNull(_server.HandleMessage(batch.ToString(Formatting.None)));
        }

        [TestMethod]
        public void Batch_ThatIsEmpty_IsAnInvalidRequest()
        {
            var response = (JObject)_server.HandleMessage("[]");

            Assert.AreEqual(-32600, (int)response["error"]["code"]);
        }

        [TestMethod]
        public void Batch_MayCallTools()
        {
            var batch = new JArray(
                new JObject { ["jsonrpc"] = "2.0", ["id"] = "a", ["method"] = "tools/list" },
                new JObject
                {
                    ["jsonrpc"] = "2.0", ["id"] = "b", ["method"] = "tools/call",
                    ["params"] = new JObject { ["name"] = "config", ["arguments"] = new JObject { ["positionals"] = new JArray("list") } },
                });

            var response = (JArray)_server.HandleMessage(batch.ToString(Formatting.None));

            Assert.AreEqual(2, response.Count);
            StringAssert.Contains((string)response[1]["result"]["content"][0]["text"], "assembly-kit-path");
        }

        [TestMethod]
        public void ToolsCall_WithJson_ReturnsTheAnswerAsStructuredContentToo()
        {
            MapHexFile.CreateMapHex(_dir, "map", "warhammer3", "test_campaign", 8, 6, 0x14);

            var response = Call("query", new JObject
            {
                ["map"]      = Path.Combine(_dir, "map.hex"),
                ["json"]     = true,
                ["swatches"] = true,
                ["layer"]    = new JArray("roads"),
            });

            Assert.IsFalse((bool)response["result"]["isError"], ResultText(response));
            Assert.IsNotNull(response["result"]["structuredContent"]["swatches"]["roads"]);
            Assert.AreEqual(
                response["result"]["structuredContent"].ToString(Formatting.None),
                JObject.Parse((string)response["result"]["content"][0]["text"]).ToString(Formatting.None),
                "The text block must carry the same JSON.");
        }

        [TestMethod]
        public void ToolsCall_WithoutJson_HasNoStructuredContent()
        {
            var response = Call("config", new JObject { ["positionals"] = new JArray("list") });

            Assert.IsNull(response["result"]["structuredContent"]);
        }

        [TestMethod]
        public void ToolsCall_WithAProgressToken_ReportsEachOutputLine()
        {
            var request = new JObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"]      = "config",
                    ["arguments"] = new JObject { ["positionals"] = new JArray("list") },
                    ["_meta"]     = new JObject { ["progressToken"] = "t1" },
                },
            };

            _server.HandleMessage(request.ToString(Formatting.None));

            var notifications = _output.ToString().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToList();
            Assert.IsTrue(notifications.Count > 1, "A listing of settings is many lines.");
            foreach (var notification in notifications)
            {
                Assert.AreEqual("notifications/progress", (string)notification["method"]);
                Assert.AreEqual("t1", (string)notification["params"]["progressToken"]);
            }

            CollectionAssert.AreEqual(
                Enumerable.Range(1, notifications.Count).ToArray(),
                notifications.Select(n => (int)n["params"]["progress"]).ToArray());
            Assert.IsTrue(notifications.Any(n => ((string)n["params"]["message"]).Contains("assembly-kit-path")));
        }

        [TestMethod]
        public void ToolsCall_WithoutAProgressToken_SendsNoNotifications()
        {
            Call("config", new JObject { ["positionals"] = new JArray("list") });

            Assert.AreEqual(string.Empty, _output.ToString());
        }

        [TestMethod]
        public void Run_AnswersAPingWhileAToolIsStillRunning()
        {
            var started = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var input   = new BlockingReader();
            var output  = new LineQueueWriter();
            var server  = new McpServer(input, output, new[] { SlowTool(started, release) });
            var run     = Task.Run(() => server.Run());

            input.Feed(ToolCall(1, "slow"));
            Assert.IsTrue(started.Wait(5000), "The tool should have started.");
            input.Feed(Request(2, "ping"));

            Assert.AreEqual(2, (int)output.Take()["id"], "The ping must be answered before the tool finishes.");
            Assert.IsFalse(release.IsSet);

            release.Set();
            Assert.AreEqual(1, (int)output.Take()["id"]);

            input.End();
            Assert.IsTrue(run.Wait(5000), "Run should return once input ends.");
        }

        [TestMethod]
        public void Run_ACancelledQueuedCall_NeverRunsAndGetsNoResponse()
        {
            var started = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var ran     = false;
            var marker  = new McpTool("marker", "d", new CliOptions(), new Dictionary<string, string>(), new JObject(), a => { ran = true; return 0; });
            var input   = new BlockingReader();
            var output  = new LineQueueWriter();
            var server  = new McpServer(input, output, new[] { SlowTool(started, release), marker });
            var run     = Task.Run(() => server.Run());

            input.Feed(ToolCall(1, "slow"));
            Assert.IsTrue(started.Wait(5000));
            input.Feed(ToolCall(2, "marker"));
            input.Feed(Cancel(2));
            input.Feed(Request(3, "ping"));
            Assert.AreEqual(3, (int)output.Take()["id"]);

            release.Set();
            Assert.AreEqual(1, (int)output.Take()["id"]);

            input.End();
            Assert.IsTrue(run.Wait(5000));
            Assert.IsFalse(ran, "A call cancelled before it started must not run.");
            Assert.IsNull(output.TryTake(), "A cancelled call must get no response.");
        }

        [TestMethod]
        public void Run_ACancelledRunningCall_GetsNoResponse()
        {
            var started = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var input   = new BlockingReader();
            var output  = new LineQueueWriter();
            var server  = new McpServer(input, output, new[] { SlowTool(started, release) });
            var run     = Task.Run(() => server.Run());

            input.Feed(ToolCall(1, "slow"));
            Assert.IsTrue(started.Wait(5000));
            input.Feed(Cancel(1));
            input.Feed(Request(2, "ping"));
            Assert.AreEqual(2, (int)output.Take()["id"]);

            release.Set();
            input.End();
            Assert.IsTrue(run.Wait(5000));
            Assert.IsNull(output.TryTake());
        }

        private static McpTool SlowTool(ManualResetEventSlim started, ManualResetEventSlim release)
        {
            return new McpTool("slow", "d", new CliOptions(), new Dictionary<string, string>(), new JObject(), args =>
            {
                started.Set();
                release.Wait(10000);
                return 0;
            });
        }

        private static string Request(int id, string method)
        {
            return new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method }.ToString(Formatting.None);
        }

        private static string ToolCall(int id, string tool)
        {
            return new JObject
            {
                ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call",
                ["params"] = new JObject { ["name"] = tool },
            }.ToString(Formatting.None);
        }

        private static string Cancel(int requestId)
        {
            return new JObject
            {
                ["jsonrpc"] = "2.0", ["method"] = "notifications/cancelled",
                ["params"] = new JObject { ["requestId"] = requestId },
            }.ToString(Formatting.None);
        }

        private sealed class BlockingReader : TextReader
        {
            private readonly BlockingCollection<string> _lines = new BlockingCollection<string>();

            public void Feed(string line) => _lines.Add(line);

            public void End() => _lines.CompleteAdding();

            public override string ReadLine()
            {
                return _lines.TryTake(out var line, Timeout.Infinite) ? line : null;
            }
        }

        private sealed class LineQueueWriter : TextWriter
        {
            private readonly BlockingCollection<string> _lines = new BlockingCollection<string>();

            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

            public override void WriteLine(string value) => _lines.Add(value);

            public JObject Take()
            {
                Assert.IsTrue(_lines.TryTake(out var line, 5000), "Expected a message from the server.");
                return JObject.Parse(line);
            }

            public JObject TryTake()
            {
                return _lines.TryTake(out var line, 200) ? JObject.Parse(line) : null;
            }
        }

        private JObject Send(int id, string method, JObject parameters = null)
        {
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
            if (parameters != null)
            {
                request["params"] = parameters;
            }

            return (JObject)_server.HandleMessage(request.ToString());
        }

        private JObject Call(string tool, JObject arguments)
        {
            return Send(1, "tools/call", new JObject { ["name"] = tool, ["arguments"] = arguments });
        }

        private string[] RequiredOf(string tool)
        {
            var required = ListTools().Single(t => (string)t["name"] == tool)["inputSchema"]["required"];
            return required == null ? new string[0] : required.Select(t => (string)t).ToArray();
        }

        private string[] EnumOf(string tool, string argument)
        {
            var property = ListTools().Single(t => (string)t["name"] == tool)["inputSchema"]["properties"][argument];
            var values   = property["enum"] ?? property["items"]?["enum"];
            return values?.Select(t => (string)t).ToArray();
        }

        private JArray ListTools()
        {
            return (JArray)Send(1, "tools/list")["result"]["tools"];
        }

        private static McpTool FindTool(string name)
        {
            return McpToolCatalog.Create().Single(t => t.Name == name);
        }

        private static string ResultText(JObject response)
        {
            return string.Join("\n", response["result"]["content"].Select(c => (string)c["text"]));
        }
    }
}
