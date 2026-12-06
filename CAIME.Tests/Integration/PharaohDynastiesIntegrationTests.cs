using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CAIME.Pathfinding;
using CAIME.Tests.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CAIME.Tests.Integration
{
    /// <summary>
    /// Checks the region numbers of the processed files for Pharaoh Dynasties maps, whose map.hex
    /// keeps one combined region list that mixes land and sea regions. CA's files number every
    /// region by its place in that list, as map_data.esf does, not land regions first.
    ///
    /// <para>
    /// The data lives outside the repository: set <c>CAIME_PHARAOH_MAP_DATA_DIR</c> to a folder of
    /// <c>&lt;map&gt;</c> folders, each with the Dynasties Assembly Kit's map.hex and the game's
    /// pathfinding.ppd and trade_routes.ptd (from its packs). A map without one of the two is skipped
    /// for it; without any, the test is inconclusive. See also
    /// <see cref="MapDataWriterIntegrationTests.Write_RealPharaohMaps_MatchTheGamesFiles"/>.
    /// </para>
    /// </summary>
    [TestClass]
    public class PharaohDynastiesIntegrationTests
    {
        private const string DATA_DIR_VARIABLE = "CAIME_PHARAOH_MAP_DATA_DIR";

        [TestInitialize]
        public void Setup()
        {
            MapHexHarness.ResetStaticMaskState();
        }

        // TILE_GROUPS_ARRAY holds each tile group's region number, plus one, and ROAD_SEGMENTS the
        // region pairs each road joins. Both must match the game's file byte for byte.
        [TestMethod]
        public void Pathfinding_TileGroupsAndRoads_MatchTheGamesFile()
        {
            var tested = new List<string>();

            foreach (var folder in MapFolders("pathfinding.ppd"))
            {
                var test = new PathfindingTestCase(Path.GetFileName(folder), Path.Combine(folder, "map.hex"), Path.Combine(folder, "pathfinding.ppd"), null, null);
                var map  = test.LoadPreparedMap();
                var ppd  = test.ReadPpd();

                AssertSameBytes(test.MapName, "TILE_GROUPS_ARRAY", ppd.TileGroupsRaw,
                    PpdSection.Serialize(w => PathfindingExporter.WriteTileGroups(w, PathfindingPipeline.ComputeTileGroups(map))));

                AssertSameBytes(test.MapName, "ROAD_SEGMENTS", ppd.RoadSegmentsRaw,
                    PpdSection.Serialize(w => PathfindingExporter.WriteRoads(w, map, PathfindingPipeline.ComputeRoads(map))));

                tested.Add(test.MapName);
            }

            Console.WriteLine($"Verified tile groups and roads for {string.Join(", ", tested)}");
        }

        // The routes join regions by number; the set of joined pairs must be the game's.
        [TestMethod]
        public void TradeRoutes_RegionPairs_MatchTheGamesFile()
        {
            foreach (var folder in MapFolders("trade_routes.ptd"))
            {
                var mapName = Path.GetFileName(folder);
                var written = Path.Combine(Path.GetTempPath(), $"caime_dynasties_{mapName}_{Guid.NewGuid():N}.ptd");

                try
                {
                    TradeRoutesPipeline.Export(Path.Combine(folder, "map.hex"), written);
                    var generated = PtdFile.Read(written);
                    var reference = PtdFile.Read(Path.Combine(folder, "trade_routes.ptd"));

                    CollectionAssert.AreEqual(reference.LandRegions.ToList(), generated.LandRegions.ToList(), $"{mapName}: land region table");
                    AssertSamePairs(mapName, "land", reference.LandRoutes, generated.LandRoutes);
                    AssertSamePairs(mapName, "sea",  reference.SeaRoutes,  generated.SeaRoutes);
                }
                finally
                {
                    if (File.Exists(written))
                    {
                        File.Delete(written);
                    }
                }
            }
        }

        private static string[] MapFolders(string processedFile)
        {
            var dir = Environment.GetEnvironmentVariable(DATA_DIR_VARIABLE);
            var folders = string.IsNullOrEmpty(dir) || Directory.Exists(dir) == false
                ? Array.Empty<string>()
                : Directory.GetDirectories(dir).Where(folder => File.Exists(Path.Combine(folder, "map.hex")) && File.Exists(Path.Combine(folder, processedFile))).ToArray();

            if (folders.Length == 0)
            {
                Assert.Inconclusive($"No map.hex + {processedFile} pairs found. Set {DATA_DIR_VARIABLE} to enable this test.");
            }

            return folders;
        }

        private static void AssertSameBytes(string mapName, string section, byte[] expected, byte[] actual)
        {
            Assert.AreEqual(expected.Length, actual.Length, $"{mapName}: {section} size");

            for (int i = 0; i < expected.Length; ++i)
            {
                if (expected[i] != actual[i])
                {
                    Assert.Fail($"{mapName}: {section} first differs at byte {i} (expected 0x{expected[i]:X2}, got 0x{actual[i]:X2}).");
                }
            }
        }

        private static void AssertSamePairs(string mapName, string kind, IEnumerable<PtdRoute> expectedRoutes, IEnumerable<PtdRoute> actualRoutes)
        {
            var expected = new HashSet<(int, int)>(expectedRoutes.Select(r => (r.Source, r.Destination)));
            var actual   = new HashSet<(int, int)>(actualRoutes.Select(r => (r.Source, r.Destination)));

            if (expected.SetEquals(actual) == false)
            {
                Assert.Fail($"{mapName}: {kind} route pairs differ: expected {expected.Count}, got {actual.Count}; " +
                            $"missing {string.Join(", ", expected.Except(actual).Take(10))}; extra {string.Join(", ", actual.Except(expected).Take(10))}.");
            }
        }
    }
}
