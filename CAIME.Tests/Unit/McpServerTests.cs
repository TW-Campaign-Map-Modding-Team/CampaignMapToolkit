using System;
using System.IO;
using System.Linq;
using CAIME;
using CAIME.Tests.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace CAIME.Tests.Unit
{
    [TestClass]
    public class McpServerTests
    {
        private string _dir;
        private McpServer _server;

        [TestInitialize]
        public void Setup()
        {
            _dir    = MapHexHarness.CreateTempDir("caime_mcp");
            _server = new McpServer(new StringReader(string.Empty), new StringWriter(), McpToolCatalog.Create());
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
            var response = _server.HandleMessage("{not json");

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

        private JObject Send(int id, string method, JObject parameters = null)
        {
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
            if (parameters != null)
            {
                request["params"] = parameters;
            }

            return _server.HandleMessage(request.ToString());
        }

        private JObject Call(string tool, JObject arguments)
        {
            return Send(1, "tools/call", new JObject { ["name"] = tool, ["arguments"] = arguments });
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
