using System;
using System.Collections.Generic;
using System.IO;
using CAIME;
using CAIME.Tests.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CAIME.Tests.Unit
{
    /// <summary>
    /// Covers <see cref="MapHexFile"/>'s file layer: creating a map, writing it out and reading it
    /// back. Every generator test in this suite starts from a loaded map.hex, so a serialisation
    /// regression surfaces there as a confusing golden-master diff rather than a targeted failure.
    /// </summary>
    [TestClass]
    public class MapHexFileRoundTripTests
    {
        private string _dir;

        [TestInitialize]
        public void Setup()
        {
            MapHexHarness.ResetStaticMaskState();
            _dir = MapHexHarness.CreateTempDir("caime_maphex_roundtrip");
        }

        [TestCleanup]
        public void Cleanup()
        {
            MapHexHarness.DeleteTempDir(_dir);
        }

        // Pharaoh Dynasties is written as 0x14 and read back as FAKE_DYNASTIES_MINOR_VER, so it is
        // covered separately below.
        private static IEnumerable<object[]> SupportedVersions => new[]
        {
            new object[] { 0x0D, "rome2"          },
            new object[] { 0x0F, "attila"         },
            new object[] { 0x12, "warhammer2"     },
            new object[] { 0x13, "three_kingdoms" },
            new object[] { 0x14, "warhammer3"     },
        };

        // CreateMapHex and Load have independent per-version branches; a mismatch in any of them
        // desynchronises the reader and corrupts everything after it.
        [TestMethod]
        [DynamicData(nameof(SupportedVersions))]
        public void CreateMapHex_ThenLoad_RoundTripsHeaderAndDimensions(int minorVersion, string gameName)
        {
            MapHexFile.CreateMapHex(_dir, "map", gameName, "test_campaign", 8, 6, minorVersion);

            var reloaded = new MapHexFile();
            Assert.IsTrue(reloaded.Load(Path.Combine(_dir, "map.hex")),
                $"Load failed for a map CreateMapHex had just written at version 0x{minorVersion:X2}.");

            Assert.AreEqual(minorVersion, reloaded.MinorFileVersion, "Minor file version");
            Assert.AreEqual(gameName,     reloaded.GameName,        "Game name");
            Assert.AreEqual("test_campaign", reloaded.CampaignMapName, "Campaign map name");
            Assert.AreEqual(8u,  reloaded.MapWidth,  "Map width");
            Assert.AreEqual(6u,  reloaded.MapHeight, "Map height");
            Assert.AreEqual(48u, reloaded.Capacity,  "Capacity");
            Assert.AreEqual(48,  reloaded.HexData.Length, "Hex data length");
        }

        // The per-hex payload is 16 bytes of bit fields sharing bytes, so an off-by-one shift
        // corrupts a neighbouring field rather than its own.
        [TestMethod]
        public void SaveThenLoad_PreservesEveryPerHexField()
        {
            var map = CreateAndLoad(0x14, "warhammer3", width: 4, height: 4);

            map.LandRegions.AddRange(new[] { "region_one", "region_two" });
            map.SeaRegions.Add("sea_one");
            map.LandGroundTypes.AddRange(new[] { "grassland", "forest" });
            map.SeaGroundTypes.Add("ocean");
            map.Climates.Add("temperate");
            map.Attritions.Add("none");
            map.AreasOfInterest.Add("capital");

            var hex = map.HexData[5];
            hex.RegionId        = 1;
            hex.GroundTypeIndex = 1;
            hex.ClimateIndex    = 0;
            hex.AttritionIndex  = 0;
            hex.InterestIndex   = 0;
            hex.TownSlotIndex   = Hex.PORT_SLOT_INDEX;
            hex.IsTownSprawl    = true;
            hex.IsPassable      = false;
            hex.IsBeach         = true;
            hex.RestrictionLvl  = 5;

            // The connectivity flags are re-derived from the masks on load, so each needs a mask.
            hex.IsRoad          = true;
            hex.RoadEdgeMask    = 0b00101010;
            hex.IsRiver         = true;
            hex.RiverEdgeMask   = 0b00010101;
            hex.IsTradeRoute    = true;
            hex.TradeRouteMask  = 0b00110011;
            hex.IsBorder        = true;
            hex.RegionEdgeMask  = 0b00001111;

            map.HexData[6].IsSea = true;

            Assert.IsTrue(map.Save(_dir, "map"), "Save returned false.");

            var reloaded = Load("map");
            var loaded   = reloaded.HexData[5];

            Assert.AreEqual(1, loaded.RegionId,        "RegionId");
            Assert.AreEqual(1, loaded.GroundTypeIndex, "GroundTypeIndex");
            Assert.AreEqual(0, loaded.ClimateIndex,    "ClimateIndex");
            Assert.AreEqual(0, loaded.AttritionIndex,  "AttritionIndex");
            Assert.AreEqual(0, loaded.InterestIndex,   "InterestIndex");
            Assert.AreEqual(Hex.PORT_SLOT_INDEX, loaded.TownSlotIndex, "TownSlotIndex");
            Assert.IsTrue (loaded.IsTownSprawl, "IsTownSprawl");
            Assert.IsFalse(loaded.IsPassable,   "IsPassable");
            Assert.IsTrue (loaded.IsBeach,      "IsBeach");
            Assert.AreEqual(5, loaded.RestrictionLvl, "RestrictionLvl");

            Assert.AreEqual(0b00101010, loaded.RoadEdgeMask,   "RoadEdgeMask");
            Assert.AreEqual(0b00010101, loaded.RiverEdgeMask,  "RiverEdgeMask");
            Assert.AreEqual(0b00110011, loaded.TradeRouteMask, "TradeRouteMask");
            Assert.AreEqual(0b00001111, loaded.RegionEdgeMask, "RegionEdgeMask");

            Assert.IsTrue(loaded.IsRoad,       "IsRoad");
            Assert.IsTrue(loaded.IsRiver,      "IsRiver");
            Assert.IsTrue(loaded.IsTradeRoute, "IsTradeRoute");
            Assert.IsTrue(loaded.IsBorder,     "IsBorder");

            Assert.IsTrue (reloaded.HexData[6].IsSea,   "Neighbouring sea hex");
            Assert.IsFalse(reloaded.HexData[6].IsBeach, "Sea and beach share one bit pair");
        }

        // ReadHexData16 derives IsRoad/IsRiver/IsTradeRoute/IsBorder from "mask > 0" - they have no
        // bit of their own. This is what makes authored-mask preservation load-bearing.
        [TestMethod]
        public void SaveThenLoad_DropsConnectivityFlagsWithoutAMask()
        {
            var map = CreateAndLoad(0x14, "warhammer3", width: 4, height: 4);

            var hex = map.HexData[5];
            hex.IsRoad       = true;
            hex.IsRiver      = true;
            hex.IsTradeRoute = true;
            hex.IsBorder     = true;

            Assert.IsTrue(map.Save(_dir, "map"), "Save returned false.");

            var loaded = Load("map").HexData[5];

            Assert.IsFalse(loaded.IsRoad,       "IsRoad without a road edge mask");
            Assert.IsFalse(loaded.IsRiver,      "IsRiver without a river edge mask");
            Assert.IsFalse(loaded.IsTradeRoute, "IsTradeRoute without a trade route mask");
            Assert.IsFalse(loaded.IsBorder,     "IsBorder without a region edge mask");
        }

        // Restriction level shares byte 8 with the Area of Interest index (AoI bits 4+, restrictions
        // bits 0-2), so only levels 0-7 survive a round trip.
        [TestMethod]
        public void SaveThenLoad_PreservesRestrictionLevelsZeroToSeven_AlongsideAreaOfInterest()
        {
            var map = CreateAndLoad(0x14, "warhammer3", width: 4, height: 4);
            map.AreasOfInterest.AddRange(new[] { "aoi_zero", "aoi_one", "aoi_two" });

            for (byte level = 0; level <= 7; ++level)
            {
                map.HexData[level].RestrictionLvl = level;
                map.HexData[level].InterestIndex  = 2;
            }

            Assert.IsTrue(map.Save(_dir, "map"), "Save returned false.");

            var reloaded = Load("map");
            for (byte level = 0; level <= 7; ++level)
            {
                Assert.AreEqual(level, reloaded.HexData[level].RestrictionLvl,
                    $"Restriction level {level} did not round-trip.");
                Assert.AreEqual(2, reloaded.HexData[level].InterestIndex,
                    $"Restriction level {level} corrupted the Area of Interest index sharing its byte.");
            }
        }

        // CA's tools store the Area of Interest index + 1 in bytes 8-9 up to bit 0 of byte 9:
        // Warhammer 3 from bit 4 (bits 4-8), Three Kingdoms from bit 3 (bits 3-8). Each index here is
        // the first whose index + 1 reaches byte 9.
        [TestMethod]
        [DataRow(0x14, "warhammer3",     16, 0b0001_0101, 0b0000_0001, DisplayName = "Warhammer 3: bits 4-8")]
        [DataRow(0x13, "three_kingdoms", 32, 0b0000_1101, 0b0000_0001, DisplayName = "Three Kingdoms: bits 3-8")]
        public void Save_WritesAreaOfInterestAtTheGamesBitPosition(int minorVersion, string gameName, int index, int expectedByte8, int expectedByte9)
        {
            var map = CreateAndLoad(minorVersion, gameName, width: 4, height: 4);
            for (int i = 0; i <= index; ++i)
                map.AreasOfInterest.Add($"aoi_{i:D2}");

            map.HexData[0].InterestIndex  = (sbyte)index;
            map.HexData[0].RestrictionLvl = 5;

            Assert.IsTrue(map.Save(_dir, "map"), "Save returned false.");

            // The hex records are followed by the CRC and, in Warhammer 3, one 4-byte trailing block
            // (count, size, blob) before it.
            var bytes    = File.ReadAllBytes(Path.Combine(_dir, "map.hex"));
            var trailing = minorVersion == 0x14 ? 12 : 0;
            var hex0     = bytes.Length - 4 - trailing - 16 * 16;

            Assert.AreEqual(expectedByte8, bytes[hex0 + 8], "Byte 8: low bits of index + 1, and restriction 5 at bits 0-2.");
            Assert.AreEqual(expectedByte9, bytes[hex0 + 9], "Byte 9: the top bit of index + 1.");

            Assert.AreEqual(index, Load("map").HexData[0].InterestIndex, "InterestIndex");
        }

        // Only hexes are limited: a Warhammer 3 list can hold more than 31 names (Immortal Empires
        // Expanded has 44), as long as no hex uses the ones past index 30.
        [TestMethod]
        public void SaveThenLoad_WarhammerThreeKeepsAreasOfInterestPastTheHexLimit()
        {
            var map = CreateAndLoad(0x14, "warhammer3", width: 4, height: 4);
            for (int i = 0; i < 44; ++i)
                map.AreasOfInterest.Add($"aoi_{i:D2}");

            map.HexData[0].InterestIndex = 30;

            Assert.IsTrue(map.Save(_dir, "map"), "Save returned false.");

            var reloaded = Load("map");
            CollectionAssert.AreEqual(map.AreasOfInterest, reloaded.AreasOfInterest, "Areas of interest list");
            Assert.AreEqual(30, reloaded.HexData[0].InterestIndex, "InterestIndex");
        }

        // The Assembly Kit's map_data builder ignores byte 9 past bit 0, so Warhammer 3 hexes can use
        // only the first 31 areas of interest. Saving past that must fail rather than lose the index.
        [TestMethod]
        public void Save_WarhammerThreeAreaOfInterestPastIndex30_IsRefused()
        {
            var map = CreateAndLoad(0x14, "warhammer3", width: 4, height: 4);
            for (int i = 0; i < 32; ++i)
                map.AreasOfInterest.Add($"aoi_{i:D2}");

            map.HexData[0].InterestIndex = 30;
            Assert.IsTrue(map.Save(_dir, "map"), "Index 30, the last that fits, must save.");

            map.HexData[0].InterestIndex = 31;
            Assert.ThrowsException<System.OverflowException>(() => map.Save(_dir, "map"));
        }

        // Rome II uses the 8-byte layout, which has no Area of Interest, trade route or region edge field.
        [TestMethod]
        public void SaveThenLoad_Rome2EightByteLayout_PreservesItsSupportedFields()
        {
            var map = CreateAndLoad(0x0D, "rome2", width: 4, height: 4);

            map.LandRegions.AddRange(new[] { "region_one", "region_two" });
            map.LandGroundTypes.AddRange(new[] { "grassland", "forest" });
            map.Climates.Add("temperate");
            map.Attritions.Add("none");

            var hex = map.HexData[3];
            hex.RegionId        = 1;
            hex.GroundTypeIndex = 1;
            hex.TownSlotIndex   = Hex.MAIN_SLOT_INDEX;
            hex.IsTownSprawl    = true;
            hex.IsPassable      = false;
            hex.IsRoad          = true;
            hex.RoadEdgeMask    = 0b00001001;

            Assert.IsTrue(map.Save(_dir, "map"), "Save returned false.");

            var loaded = Load("map").HexData[3];

            Assert.AreEqual(1, loaded.RegionId,        "RegionId");
            Assert.AreEqual(1, loaded.GroundTypeIndex, "GroundTypeIndex");
            Assert.AreEqual(Hex.MAIN_SLOT_INDEX, loaded.TownSlotIndex, "TownSlotIndex");
            Assert.IsTrue (loaded.IsTownSprawl, "IsTownSprawl");
            Assert.IsFalse(loaded.IsPassable,   "IsPassable");
            Assert.AreEqual(0b00001001, loaded.RoadEdgeMask, "RoadEdgeMask");
        }

        // Dynasties is written as 0x14 but held in memory as FAKE_DYNASTIES_MINOR_VER. Getting either
        // side of that translation wrong makes the file unreadable by the game.
        [TestMethod]
        public void DynastiesMap_IsHeldAsFakeMinorVersion_ButWrittenBackAsZero14()
        {
            MapHexFile.CreateMapHex(_dir, "map", "phar", "dynasties_campaign", 4, 4, 0x14);

            var map = Load("map");
            Assert.AreEqual(MapHexFile.FAKE_DYNASTIES_MINOR_VER, map.MinorFileVersion,
                "A 'phar' map written as 0x14 must be promoted to the in-app Dynasties version.");

            Assert.IsTrue(map.Save(_dir, "resaved"), "Save returned false.");

            using (var br = new BinaryReader(File.OpenRead(Path.Combine(_dir, "resaved.hex"))))
            {
                br.ReadInt32();
                Assert.AreEqual(0x14, br.ReadInt32(),
                    "The in-app Dynasties marker leaked into the file - the game would reject it.");
            }

            Assert.AreEqual(MapHexFile.FAKE_DYNASTIES_MINOR_VER, Load("resaved").MinorFileVersion,
                "The re-saved Dynasties map did not load back as a Dynasties map.");
        }

        // Dynasties stores one combined region array on disk while the app keeps land and sea
        // separate, so every RegionId is rewritten on save and restored on load via the remap table.
        [TestMethod]
        public void DynastiesMap_RoundTripsSeparateLandAndSeaRegionIndices()
        {
            MapHexFile.CreateMapHex(_dir, "map", "phar", "dynasties_campaign", 4, 4, 0x14);

            var map = Load("map");
            map.LandRegions.AddRange(new[] { "land_one", "land_two" });
            map.SeaRegions.AddRange(new[] { "sea_one" });

            map.HexData[0].RegionId = 0;
            map.HexData[1].RegionId = 1;
            map.HexData[2].RegionId = 2;
            map.HexData[2].IsSea    = true;

            Assert.IsTrue(map.Save(_dir, "map"), "Save returned false.");

            Assert.AreEqual(0, map.HexData[0].RegionId, "Save left hex 0 holding a combined index.");
            Assert.AreEqual(1, map.HexData[1].RegionId, "Save left hex 1 holding a combined index.");
            Assert.AreEqual(2, map.HexData[2].RegionId, "Save left hex 2 holding a combined index.");

            var reloaded = Load("map");
            CollectionAssert.AreEqual(new List<string> { "land_one", "land_two" }, reloaded.LandRegions, "Land regions");
            CollectionAssert.AreEqual(new List<string> { "sea_one" },              reloaded.SeaRegions,  "Sea regions");

            Assert.AreEqual(0, reloaded.HexData[0].RegionId, "hex 0 region index");
            Assert.AreEqual(1, reloaded.HexData[1].RegionId, "hex 1 region index");
            Assert.AreEqual(2, reloaded.HexData[2].RegionId, "hex 2 region index");
        }

        // Dynasties keeps its combined region list in the file's own order, with no database: a
        // renamed region keeps its place though the land list re-sorts, and an added one goes last.
        [TestMethod]
        public void DynastiesMap_SavesInTheFilesOwnRegionOrder()
        {
            MapHexFile.CreateMapHex(_dir, "map", "phar", "dynasties_campaign", 4, 4, 0x14);

            var map = Load("map");
            map.LandRegions.AddRange(new[] { "land_b", "land_c" });
            map.SeaRegions.AddRange(new[] { "sea_a" });
            map.HexData[0].RegionId = 0;
            Assert.IsTrue(map.Save(_dir, "map"), "First save returned false.");

            map = Load("map");
            CollectionAssert.AreEqual(new[] { "land_b", "land_c", "sea_a" }, map.CombinedRegionOrder, "Precondition");

            var editor = new MapHexEditor(map, null);
            Assert.IsTrue(editor.RenameRegion("land_b", "land_z"), "Rename failed.");
            editor.CreateNewRegion("land_a", false);
            Assert.IsTrue(map.Save(_dir, "map"), "Second save returned false.");

            var reloaded = Load("map");
            CollectionAssert.AreEqual(new[] { "land_z", "land_c", "sea_a", "land_a" }, reloaded.CombinedRegionOrder,
                "The renamed region must keep its place and the new one go last.");
            Assert.AreEqual("land_z", reloaded.GetRegionName(reloaded.HexData[0].RegionId), "hex 0 region");
        }

        // Deleting a region and renaming another onto its name must not list the name twice: that
        // gave one region two places and wrote its hexes past the end of the list.
        [TestMethod]
        public void DynastiesMap_RenameOntoARegionDeletedSinceTheLastSave_KeepsEveryRegionOnce()
        {
            MapHexFile.CreateMapHex(_dir, "map", "phar", "dynasties_campaign", 4, 4, 0x14);

            var map = Load("map");
            map.LandRegions.AddRange(new[] { "land_a", "land_b", "land_c" });
            Assert.IsTrue(map.Save(_dir, "map"), "First save returned false.");

            map = Load("map");
            map.HexData[1].RegionId = 2;   // land_c

            var editor = new MapHexEditor(map, null);
            Assert.IsTrue(editor.DeleteRegion("land_b"), "Delete failed.");
            Assert.IsTrue(editor.RenameRegion("land_c", "land_b"), "Rename failed.");
            Assert.IsTrue(map.Save(_dir, "map"), "Second save returned false.");

            var reloaded = Load("map");
            CollectionAssert.AreEqual(new[] { "land_a", "land_b" }, reloaded.CombinedRegionOrder);
            Assert.AreEqual("land_b", reloaded.GetRegionName(reloaded.HexData[1].RegionId), "The renamed region's hex");
        }

        // An auto-save writes the same order, but only a save of the project fixes where regions
        // added since go: land regions first, then sea, whenever the auto-saves happened to run.
        [TestMethod]
        public void DynastiesMap_AutoSave_LeavesNewRegionsFreeToMove()
        {
            MapHexFile.CreateMapHex(_dir, "map", "phar", "dynasties_campaign", 4, 4, 0x14);

            var map = Load("map");
            map.LandRegions.Add("land_m");
            Assert.IsTrue(map.Save(_dir, "map"), "First save returned false.");

            map = Load("map");
            var editor = new MapHexEditor(map, null);
            editor.CreateNewRegion("sea_s", true);
            Assert.IsTrue(map.Save(_dir, "autosave", clearDirtyFlag: false), "Auto-save returned false.");
            CollectionAssert.AreEqual(new[] { "land_m", "sea_s" }, Load("autosave").CombinedRegionOrder, "Auto-save order");

            editor.CreateNewRegion("land_a", false);
            Assert.IsTrue(map.Save(_dir, "map"), "Second save returned false.");

            CollectionAssert.AreEqual(new[] { "land_m", "land_a", "sea_s" }, Load("map").CombinedRegionOrder,
                "Regions added since the last save go at the end, land first, then sea.");
        }

        // CA's phar_combi lists its regions in no alphabetical order. Adding or renaming one used to
        // sort the whole list and update only that region's hexes, which put about a tenth of the
        // map's hexes in the wrong region.
        [TestMethod]
        public void DynastiesMap_UnsortedRegions_AddAndRenameLeaveEveryHexInItsRegion()
        {
            MapHexFile.CreateMapHex(_dir, "map", "phar", "dynasties_campaign", 4, 4, 0x14);

            var map = Load("map");
            map.LandRegions.AddRange(new[] { "land_c", "land_a" });
            map.SeaRegions.Add("sea_a");
            Assert.IsTrue(map.Save(_dir, "map"), "First save returned false.");

            map = Load("map");
            map.HexData[0].RegionId = 0;   // land_c
            map.HexData[1].RegionId = 1;   // land_a
            map.HexData[2].RegionId = 2;   // sea_a

            var editor = new MapHexEditor(map, null);
            editor.CreateNewRegion("land_b", false);
            Assert.IsTrue(editor.RenameRegion("land_c", "land_z"), "Rename failed.");
            AssertHexRegions(map, "after the edits", "land_z", "land_a", "sea_a");

            Assert.IsTrue(map.Save(_dir, "map"), "Second save returned false.");

            var reloaded = Load("map");
            CollectionAssert.AreEqual(new[] { "land_z", "land_a", "sea_a", "land_b" }, reloaded.CombinedRegionOrder);
            AssertHexRegions(reloaded, "after reloading", "land_z", "land_a", "sea_a");
        }

        // Only Dynasties maps keep their order. Any other map is sorted again after an edit, even
        // one whose lists were not sorted to begin with, and every hex stays in its region.
        [TestMethod]
        public void TwoListMap_UnsortedRegions_AreSortedOnEditKeepingEveryHex()
        {
            MapHexFile.CreateMapHex(_dir, "map", "warhammer3", "test_campaign", 4, 4, 0x14);

            var map = Load("map");
            map.LandRegions.AddRange(new[] { "land_c", "land_a" });
            map.HexData[0].RegionId = 0;   // land_c
            map.HexData[1].RegionId = 1;   // land_a

            var editor = new MapHexEditor(map, null);
            editor.CreateNewRegion("land_b", false);
            CollectionAssert.AreEqual(new List<string> { "land_a", "land_b", "land_c" }, map.LandRegions, "After adding");

            Assert.IsTrue(editor.RenameRegion("land_a", "land_0"), "Rename failed.");
            CollectionAssert.AreEqual(new List<string> { "land_0", "land_b", "land_c" }, map.LandRegions, "After renaming");
            AssertHexRegions(map, "after the edits", "land_c", "land_0");
        }

        // The order the next save writes, which the Pharaoh index check compares against and the
        // processed files number regions by: on a Dynasties map the file's own order first, then
        // the regions added since, land then sea.
        [TestMethod]
        public void DynastiesMap_SavedRegionOrder_IncludesRegionsAddedSinceTheLastSave()
        {
            MapHexFile.CreateMapHex(_dir, "map", "phar", "dynasties_campaign", 4, 4, 0x14);

            var map = Load("map");
            map.LandRegions.AddRange(new[] { "land_m", "land_c" });
            map.SeaRegions.Add("sea_s");
            Assert.IsTrue(map.Save(_dir, "map"), "First save returned false.");

            map = Load("map");
            var editor = new MapHexEditor(map, null);
            editor.CreateNewRegion("sea_a", true);
            editor.CreateNewRegion("land_a", false);

            var expected = new List<string> { "land_m", "land_c", "sea_s", "land_a", "sea_a" };
            CollectionAssert.AreEqual(expected, map.SavedRegionOrder(), "Before saving");

            Assert.IsTrue(map.Save(_dir, "map"), "Second save returned false.");
            CollectionAssert.AreEqual(expected, Load("map").CombinedRegionOrder, "What the save wrote");
        }

        // A map whose regions are out of order, from a tool other than CA's or CAIME, is sorted
        // when it is opened: hexes and colours move with their regions, and the map needs saving.
        // Base Pharaoh's two-list maps are sorted like any other game's.
        [DataTestMethod]
        [DataRow("warhammer3", 0x14)]
        [DataRow("phar", 0x12)]
        public void TwoListMap_UnsortedRegions_AreSortedOnLoad(string game, int version)
        {
            MapHexFile.CreateMapHex(_dir, "map", game, "test_campaign", 4, 4, version);

            var map = Load("map");
            map.LandRegions.AddRange(new[] { "land_c", "land_a" });
            map.SeaRegions.AddRange(new[] { "sea_b", "sea_a" });
            map.HexData[0].RegionId = 0;   // land_c
            map.HexData[1].RegionId = 1;   // land_a
            map.HexData[2].RegionId = 2;   // sea_b
            map.HexData[3].RegionId = 3;   // sea_a
            var colourOfLandC = map.ColoursLand.Colours[0];
            var colourOfSeaB  = map.ColoursSea.Colours[0];
            Assert.IsTrue(map.Save(_dir, "map"), "Save returned false.");

            var reloaded = Load("map");
            CollectionAssert.AreEqual(new List<string> { "land_a", "land_c" }, reloaded.LandRegions, "Land regions");
            CollectionAssert.AreEqual(new List<string> { "sea_a", "sea_b" }, reloaded.SeaRegions, "Sea regions");
            AssertHexRegions(reloaded, "after loading", "land_c", "land_a", "sea_b", "sea_a");
            Assert.AreEqual(colourOfLandC, reloaded.ColoursLand.Colours[1], "land_c's colour");
            Assert.AreEqual(colourOfSeaB, reloaded.ColoursSea.Colours[1], "sea_b's colour");
            Assert.IsTrue(reloaded.IsDirty, "A map sorted on load needs saving.");
        }

        // A list in alphabetical order, as all of CA's two-list maps are, stays that way, and a
        // renamed region takes its colour along to its new place.
        [TestMethod]
        public void TwoListMap_SortedRegions_StaySortedAndKeepTheirColours()
        {
            MapHexFile.CreateMapHex(_dir, "map", "warhammer3", "test_campaign", 4, 4, 0x14);

            var map = Load("map");
            map.LandRegions.AddRange(new[] { "land_a", "land_c" });
            map.HexData[0].RegionId = 0;   // land_a
            map.HexData[1].RegionId = 1;   // land_c

            var editor = new MapHexEditor(map, null);
            editor.CreateNewRegion("land_b", false);
            CollectionAssert.AreEqual(new List<string> { "land_a", "land_b", "land_c" }, map.LandRegions, "After adding");

            var colourOfA = map.ColoursLand.Colours[0];
            var colourOfB = map.ColoursLand.Colours[1];
            var colourOfC = map.ColoursLand.Colours[2];

            Assert.IsTrue(editor.RenameRegion("land_a", "land_z"), "Rename failed.");
            CollectionAssert.AreEqual(new List<string> { "land_b", "land_c", "land_z" }, map.LandRegions, "After renaming");
            AssertHexRegions(map, "after the edits", "land_z", "land_c");

            Assert.AreEqual(colourOfB, map.ColoursLand.Colours[0], "land_b's colour");
            Assert.AreEqual(colourOfC, map.ColoursLand.Colours[1], "land_c's colour");
            Assert.AreEqual(colourOfA, map.ColoursLand.Colours[2], "The renamed region's colour");
        }

        private static void AssertHexRegions(MapHexFile map, string when, params string[] expected)
        {
            for (int hex = 0; hex < expected.Length; ++hex)
            {
                Assert.AreEqual(expected[hex], map.GetRegionName(map.HexData[hex].RegionId), $"Hex {hex}'s region {when}.");
            }
        }

        [TestMethod]
        public void Load_UnsupportedMinorVersion_ReturnsFalse()
        {
            MapHexFile.CreateMapHex(_dir, "map", "warhammer3", "test_campaign", 4, 4, 0x14);

            var path  = Path.Combine(_dir, "map.hex");
            var bytes = File.ReadAllBytes(path);
            bytes[4] = 0x7E;
            File.WriteAllBytes(path, bytes);

            Assert.IsFalse(new MapHexFile().Load(path), "An unsupported file version must not load.");
        }

        [TestMethod]
        public void Load_NullOrEmptyPath_ReturnsFalseWithoutThrowing()
        {
            Assert.IsFalse(new MapHexFile().Load(null), "A null path must be rejected.");
            Assert.IsFalse(new MapHexFile().Load(string.Empty), "An empty path must be rejected.");
        }

        // Save writes a .bin first and appends the CRC into the .hex; the intermediate must not survive.
        [TestMethod]
        public void Save_LeavesNoIntermediateBinFile_AndOverwritesInPlace()
        {
            var map = CreateAndLoad(0x14, "warhammer3", width: 4, height: 4);

            Assert.IsTrue(map.Save(_dir, "map"), "First save returned false.");
            Assert.IsFalse(File.Exists(Path.Combine(_dir, "map.bin")), "A stray .bin was left by the first save.");

            map.HexData[0].IsSea = true;
            Assert.IsTrue(map.Save(_dir, "map"), "Overwriting save returned false.");
            Assert.IsFalse(File.Exists(Path.Combine(_dir, "map.bin")), "A stray .bin was left by the overwriting save.");

            Assert.IsTrue(Load("map").HexData[0].IsSea, "The overwriting save did not take effect.");
        }

        // Auto-saves and backups write to a side file, so the project keeps its unsaved changes.
        [TestMethod]
        public void Save_ClearsDirtyFlagOnlyWhenAsked()
        {
            var map = CreateAndLoad(0x14, "warhammer3", width: 4, height: 4);

            map.SetDirty();
            Assert.IsTrue(map.IsDirty, "SetDirty did not mark the map dirty.");

            Assert.IsTrue(map.Save(_dir, "autosave", clearDirtyFlag: false));
            Assert.IsTrue(map.IsDirty, "An auto-save must leave unsaved changes flagged.");

            Assert.IsTrue(map.Save(_dir, "map"));
            Assert.IsFalse(map.IsDirty, "A normal save must clear the dirty flag.");
        }

        // A stale Index makes every later neighbour lookup and dirty-hex record point at the wrong cell.
        [TestMethod]
        public void ResizeMapHex_GrowingMap_ShiftsOriginalContentAndRestampsCoordinates()
        {
            var map = MapHexHarness.BuildGrid(4, 3);

            for (int i = 0; i < 12; ++i)
                map.HexData[i].GroundTypeIndex = (sbyte)i;

            map.ResizeMapHex(new MapPadding(left: 2, right: 2, top: 1, bottom: 1));

            Assert.AreEqual(8u,  map.MapWidth,  "Width");
            Assert.AreEqual(5u,  map.MapHeight, "Height");
            Assert.AreEqual(40u, map.Capacity,  "Capacity");
            Assert.AreEqual(40,  map.HexData.Length, "Hex data length");

            Assert.AreEqual(0,  map.HexData[1 * 8 + 2].GroundTypeIndex, "Original hex 0 did not land at (2,1).");
            Assert.AreEqual(11, map.HexData[3 * 8 + 5].GroundTypeIndex, "Original hex 11 did not land at (5,3).");

            for (int row = 0; row < 5; ++row)
            {
                for (int col = 0; col < 8; ++col)
                {
                    var hex = map.HexData[row * 8 + col];
                    Assert.AreEqual(col,           hex.Q,     $"Q at ({col},{row})");
                    Assert.AreEqual(row,           hex.R,     $"R at ({col},{row})");
                    Assert.AreEqual(row * 8 + col, hex.Index, $"Index at ({col},{row})");
                }
            }
        }

        // Odd columns sit half a hex off even ones, so the padding must move every hex to a column
        // of the same parity, or the hexes that touched would no longer touch.
        [DataTestMethod]
        [DataRow(2, 0, 0, 0)]
        [DataRow(0, 2, 0, 0)]
        [DataRow(2, 2, 1, 1)]
        [DataRow(0, 0, 1, 0)]
        [DataRow(0, 0, 0, 1)]
        [DataRow(4, -2, 3, -1)]
        public void ResizeMapHex_KeepsEveryOriginalHexNextToTheSameNeighbours(int left, int right, int top, int bottom)
        {
            const int width = 6, height = 5;
            var map = MapHexHarness.BuildGrid(width, height);
            for (int i = 0; i < width * height; ++i)
                map.HexData[i].GroundTypeIndex = (sbyte)i;

            var before = map.HexData;
            map.ResizeMapHex(new MapPadding(left, right, top, bottom));

            for (int row = 0; row < height; ++row)
            {
                for (int col = 0; col < width; ++col)
                {
                    var neighboursBefore = NeighbourGroundTypes(before, width, height, col, row);
                    var neighboursAfter  = NeighbourGroundTypes(map.HexData, (int)map.MapWidth, (int)map.MapHeight, col + left, row + bottom);

                    if (neighboursBefore.Count == HexGridUtility.NEIGHBOURS_COUNT && neighboursAfter.Count == HexGridUtility.NEIGHBOURS_COUNT)
                    {
                        CollectionAssert.AreEquivalent(neighboursBefore, neighboursAfter, $"Neighbours of original hex ({col},{row})");
                    }
                }
            }
        }

        [DataTestMethod]
        [DataRow(1, 1, 0, 0)]
        [DataRow(1, 0, 0, 0)]
        [DataRow(0, 1, 0, 0)]
        [DataRow(-6, 0, 0, 0)]
        [DataRow(0, 0, -2, -2)]
        public void ResizeMapHex_RefusedPadding_LeavesTheMapAlone(int left, int right, int top, int bottom)
        {
            var map      = MapHexHarness.BuildGrid(4, 4);
            var original = map.HexData;

            Assert.ThrowsException<ArgumentException>(() => map.ResizeMapHex(new MapPadding(left, right, top, bottom)));

            Assert.AreEqual(4u, map.MapWidth,  "Width");
            Assert.AreEqual(4u, map.MapHeight, "Height");
            Assert.AreSame(original, map.HexData, "Hex data");
        }

        // Padding clamps to the nearest edge hex, so one source hex feeds several target cells.
        [TestMethod]
        public void ResizeMapHex_PaddedCells_AreIndependentClonesOfTheClampedEdgeHex()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            for (int i = 0; i < 4; ++i)
                map.HexData[i].GroundTypeIndex = (sbyte)(i + 1);

            map.ResizeMapHex(new MapPadding(left: 2, right: 2, top: 1, bottom: 1));

            var cornerPad = map.HexData[0 * 6 + 0];
            var original  = map.HexData[1 * 6 + 2];

            Assert.AreEqual(1, cornerPad.GroundTypeIndex, "Padding did not take the clamped edge hex's value.");
            Assert.AreEqual(1, original.GroundTypeIndex,  "The original hex lost its value.");
            Assert.AreNotSame(cornerPad, original, "Padded cells must not share a Hex instance with the original.");

            cornerPad.GroundTypeIndex = 99;
            Assert.AreEqual(1, original.GroundTypeIndex,
                "Editing a padded hex changed the hex it was cloned from - the instances are aliased.");
        }

        [TestMethod]
        public void ResizeMapHex_ShrinkingMap_KeepsTheRetainedRegion()
        {
            var map = MapHexHarness.BuildGrid(4, 4);
            for (int i = 0; i < 16; ++i)
                map.HexData[i].GroundTypeIndex = (sbyte)i;

            map.ResizeMapHex(new MapPadding(left: 0, right: -2, top: -2, bottom: 0));

            Assert.AreEqual(2u, map.MapWidth,  "Width");
            Assert.AreEqual(2u, map.MapHeight, "Height");
            Assert.AreEqual(4u, map.Capacity,  "Capacity");

            Assert.AreEqual(0, map.HexData[0].GroundTypeIndex, "Retained hex (0,0)");
            Assert.AreEqual(1, map.HexData[1].GroundTypeIndex, "Retained hex (1,0)");
            Assert.AreEqual(4, map.HexData[2].GroundTypeIndex, "Retained hex (0,1)");
            Assert.AreEqual(5, map.HexData[3].GroundTypeIndex, "Retained hex (1,1)");
        }

        [TestMethod]
        public void ResizeMapHex_ThenSave_WritesTheNewDimensions()
        {
            var map = CreateAndLoad(0x14, "warhammer3", width: 4, height: 4);

            map.ResizeMapHex(new MapPadding(left: 0, right: 2, top: 1, bottom: 0));
            Assert.IsTrue(map.Save(_dir, "resized"), "Save returned false.");

            var reloaded = Load("resized");
            Assert.AreEqual(6u,  reloaded.MapWidth,  "Width");
            Assert.AreEqual(5u,  reloaded.MapHeight, "Height");
            Assert.AreEqual(30u, reloaded.Capacity,  "Capacity");
            Assert.AreEqual(30,  reloaded.HexData.Length, "Hex data length");
        }

        // The ground types of the hexes around (col, row); none when (col, row) is off the map.
        private static List<int> NeighbourGroundTypes(Hex[] hexes, int width, int height, int col, int row)
        {
            var around = new List<int>();
            if (col < 0 || col >= width || row < 0 || row >= height)
                return around;

            var hex = hexes[row * width + col];
            for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
            {
                int nbrIndex = HexGridUtility.GetNeighbourIndexFast(hex, dir, width, height);
                if (nbrIndex != -1)
                    around.Add(hexes[nbrIndex].GroundTypeIndex);
            }

            return around;
        }

        // Renaming a region onto the name of another region still on the map would leave one key
        // twice. It is refused, whether the other region is land or sea, and nothing changes.
        [DataTestMethod]
        [DataRow("warhammer3", 0x14, "land_b")]
        [DataRow("warhammer3", 0x14, "sea_a")]
        [DataRow("phar",       0x14, "land_b")]
        [DataRow("phar",       0x14, "sea_a")]
        public void RenameRegion_OntoAnotherRegionsName_IsRefused(string game, int version, string takenName)
        {
            var map = CreateAndLoad(version, game, 4, 4);
            map.LandRegions.AddRange(new[] { "land_a", "land_b" });
            map.SeaRegions.Add("sea_a");

            var editor = new MapHexEditor(map, null);
            Assert.IsFalse(editor.RenameRegion("land_a", takenName), "The rename was not refused.");

            CollectionAssert.AreEqual(new List<string> { "land_a", "land_b" }, map.LandRegions, "Land regions");
            CollectionAssert.AreEqual(new List<string> { "sea_a" },            map.SeaRegions,  "Sea regions");
        }

        // Renaming a ground type, climate or attrition onto a name the map already has is refused
        // too; renaming an entry to its own name is not.
        [TestMethod]
        public void RenameOtherEntries_OntoATakenName_IsRefused()
        {
            var map = CreateAndLoad(0x14, "warhammer3", 4, 4);
            map.LandGroundTypes.Clear();
            map.LandGroundTypes.AddRange(new[] { "forest", "plain" });
            map.SeaGroundTypes.Clear();
            map.SeaGroundTypes.Add("ocean");
            map.Climates.Clear();
            map.Climates.AddRange(new[] { "cold", "hot" });
            map.Attritions.Clear();
            map.Attritions.AddRange(new[] { "desert", "snow" });

            var editor = new MapHexEditor(map, null);

            Assert.IsFalse(editor.RenameGroundType("forest", "plain"), "Ground type onto a land ground type");
            Assert.IsFalse(editor.RenameGroundType("forest", "ocean"), "Ground type onto a sea ground type");
            Assert.IsFalse(editor.RenameClimate("cold", "hot"),        "Climate");
            Assert.IsFalse(editor.RenameAttrition("desert", "snow"),   "Attrition");

            CollectionAssert.AreEqual(new List<string> { "forest", "plain" }, map.LandGroundTypes, "Land ground types");
            CollectionAssert.AreEqual(new List<string> { "cold", "hot" },     map.Climates,        "Climates");
            CollectionAssert.AreEqual(new List<string> { "desert", "snow" },  map.Attritions,      "Attritions");

            Assert.IsTrue(editor.RenameClimate("cold", "cold"), "Renaming an entry to its own name");
        }

        private MapHexFile CreateAndLoad(int minorVersion, string gameName, uint width, uint height)
        {
            MapHexFile.CreateMapHex(_dir, "map", gameName, "test_campaign", width, height, minorVersion);
            return Load("map");
        }

        private MapHexFile Load(string fileName)
        {
            var map = new MapHexFile();
            Assert.IsTrue(map.Load(Path.Combine(_dir, fileName + ".hex")), $"Load failed for {fileName}.hex.");
            return map;
        }
    }
}
