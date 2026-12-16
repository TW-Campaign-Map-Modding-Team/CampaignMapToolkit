using System.IO;
using CAIME.Exporters;
using CAIME.Tests.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CAIME.Tests.Unit
{
    /// <summary>
    /// Builds Pharaoh's phar_main map_data.esf from Templates/phar_main/map.hex and compares it,
    /// node by node, with the game's own file in TestData.
    ///
    /// <para>
    /// The template's map.hex is older than the one the game's file was built from: CA has since
    /// painted attrition on about 45,000 hexes. Each hex's attrition byte is left out of the
    /// comparison; everything else must match. With the game's attrition put back in, the
    /// writer's output is byte for byte the game's.
    /// </para>
    /// </summary>
    [TestClass]
    public class PharaohMapDataWriterTests
    {
        private const string THEATRE_INDEX      = "202976015";

        /// <summary>The db's maxx, a unit in the last place below 756.84f.</summary>
        private const float  MAX_X              = 756.83997f;

        private const int    BYTES_PER_HEX      = 5;
        private const int    ATTRITION_BYTE     = 2;

        private string _dir;

        [TestInitialize]
        public void Setup()
        {
            MapHexHarness.ResetStaticMaskState();
            _dir = MapHexHarness.CreateTempDir("caime_pharaoh_map_data");
        }

        [TestCleanup]
        public void Cleanup()
        {
            MapHexHarness.DeleteTempDir(_dir);
        }

        [TestMethod]
        public void Load_VanillaPharaohMap_Loads()
        {
            var map = new MapHexFile();

            Assert.IsTrue(map.Load(MapDataEsfComparison.FindRepoFile("Templates", "phar_main", "map.hex")));
            Assert.AreEqual(1134u, map.MapWidth);
        }

        [TestMethod]
        public void Write_PharMain_MatchesTheGamesFileApartFromAttrition()
        {
            var map = new MapHexFile();
            Assert.IsTrue(map.Load(MapDataEsfComparison.FindRepoFile("Templates", "phar_main", "map.hex")));

            var written = Path.Combine(_dir, "map_data.esf");
            File.WriteAllBytes(written, PharaohMapDataWriter.Write(map, new MapDataTheatre { Index = THEATRE_INDEX, MaxX = MAX_X }, 0));

            var comparison = new MapDataEsfComparison
            {
                MaskedArrayParent   = "HEX_MAP_DATA",
                CompareByte         = index => index % BYTES_PER_HEX != ATTRITION_BYTE,
            };

            comparison.AssertSame(MapDataEsfComparison.FindRepoFile("TestData", "campaign_maps", "phar_main", "map_data.esf"), written);
        }

        // A Dynasties map.hex stores one combined region list that mixes land and sea regions.
        // map_data.esf numbers regions in that order, as CA's phar_combi does (its 408 regions
        // byte for byte, see MapDataWriterIntegrationTests), not land first as the editor holds them.
        [TestMethod]
        public void Model_DynastiesMap_NumbersRegionsInTheSavedOrder()
        {
            MapHexFile.CreateMapHex(_dir, "map", "phar", "dynasties_campaign", 4, 4, 0x14);

            var map = Load();
            map.LandRegions.Add("land_a");
            map.SeaRegions.Add("sea_a");
            foreach (var hex in map.HexData)
            {
                hex.RegionId = 0;           // land_a
            }

            map.HexData[1].RegionId = 1;    // sea_a
            Assert.IsTrue(map.Save(_dir, "map"), "Save returned false.");

            // Added after the save, so it goes after sea_a in the combined list.
            map = Load();
            int landB = new MapHexEditor(map, null).CreateNewRegion("land_b", false);
            map.HexData[2].RegionId = landB;
            CollectionAssert.AreEqual(new[] { "land_a", "land_b" }, map.LandRegions, "Precondition: the editor holds land first.");

            var model = new MapDataModel(map, new MapDataTheatre { Index = THEATRE_INDEX, MaxX = 100f });

            CollectionAssert.AreEqual(new[] { "land_a", "sea_a", "land_b" }, model.RegionNames, "Region order");
            Assert.AreEqual(0, model.HexRegions[0], "land_a's hex");
            Assert.AreEqual(1, model.HexRegions[1], "sea_a's hex");
            Assert.AreEqual(2, model.HexRegions[2], "land_b's hex");
            Assert.IsTrue(model.IsLandRegion(2),  "land_b is a land region");
            Assert.IsFalse(model.IsLandRegion(1), "sea_a is a sea region");
        }

        private MapHexFile Load()
        {
            var map = new MapHexFile();
            Assert.IsTrue(map.Load(Path.Combine(_dir, "map.hex")), "map.hex did not load.");
            return map;
        }
    }
}
