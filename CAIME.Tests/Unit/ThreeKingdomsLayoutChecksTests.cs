using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using CAIME.Tests.Helpers;
using CAIME.Validators;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CAIME.Tests.Unit
{
    /// <summary>
    /// The Three Kingdoms rules of the Rivers and Town Slots validators, and town slots on a map whose regions
    /// are not painted yet.
    /// </summary>
    [TestClass]
    public class ThreeKingdomsLayoutChecksTests
    {
        private const uint SIZE = 30;

        private const int UP         = 0;
        private const int UP_RIGHT   = 1;
        private const int DOWN_RIGHT = 2;
        private const int DOWN       = 3;
        private const int DOWN_LEFT  = 4;
        private const int UP_LEFT    = 5;

        private const string NOT_STRAIGHT        = "do not cross straight";
        private const string UNFINISHED_JUNCTION = "without water";
        private const string SHORT_RIVER         = "starts a river of only";
        private const string BEACH_AT_TOWN       = "beach touching a town";
        private const string NO_BANNER           = "no banner";

        private ConcurrentQueue<(string Message, LogLevel Level)> _log;
        private Action<string, LogLevel> _previousSink;

        [TestInitialize]
        public void CaptureLog()
        {
            MapHexHarness.ResetStaticMaskState();
            _log          = new ConcurrentQueue<(string, LogLevel)>();
            _previousSink = LoggerViewModel.ConsoleSink;
            LoggerViewModel.ConsoleSink = (message, level) => _log.Enqueue((message, level));
        }

        [TestCleanup]
        public void ReleaseLog()
        {
            LoggerViewModel.ConsoleSink = _previousSink;
        }

        [TestMethod]
        public void Rivers_StraightRoadCrossing_Passes()
        {
            var map = Map();
            PaintRiver(map, Centre(map), UP, DOWN);
            PaintRoad(map, Centre(map), UP_RIGHT, DOWN_LEFT);

            Assert.IsTrue(ValidateRivers(map));
        }

        [TestMethod]
        public void Rivers_StraightRoadCrossing_BesideAnUnconnectedRoad_Passes()
        {
            var map = Map();
            PaintRiver(map, Centre(map), UP, DOWN);
            PaintRoad(map, Centre(map), UP_RIGHT, DOWN_LEFT);
            Neighbour(map, Centre(map), DOWN_RIGHT).IsRoad = true;

            Assert.IsTrue(ValidateRivers(map));
        }

        [TestMethod]
        public void Rivers_RoadAlongTheRiver_Fails()
        {
            var map = Map();
            PaintRiver(map, Centre(map), UP, DOWN);
            PaintRoad(map, Centre(map), UP, DOWN_LEFT);

            Assert.IsFalse(ValidateRivers(map));
            AssertLogged(NOT_STRAIGHT, LogLevel.Warning);
        }

        [TestMethod]
        public void Rivers_RoadCrossingABend_Fails()
        {
            var map = Map();
            PaintRiver(map, Centre(map), UP, DOWN_RIGHT);
            PaintRoad(map, Centre(map), UP_RIGHT, DOWN_LEFT);

            Assert.IsFalse(ValidateRivers(map));
            AssertLogged(NOT_STRAIGHT, LogLevel.Warning);
        }

        [DataTestMethod]
        [DataRow(UP, DOWN_RIGHT, DOWN_LEFT, UP, true)]
        [DataRow(UP, DOWN_RIGHT, DOWN_LEFT, DOWN, false)]
        [DataRow(DOWN, UP_RIGHT, UP_LEFT, DOWN, true)]
        [DataRow(DOWN, UP_RIGHT, UP_LEFT, UP, false)]
        public void Rivers_JunctionBesideARoad_IsNotedOnlyOnTheVerticalArm(int arm1, int arm2, int arm3, int roadSide, bool noted)
        {
            var map = Map();
            PaintRiver(map, Centre(map), arm1, arm2, arm3);
            Neighbour(map, Centre(map), roadSide).IsRoad = true;

            ValidateRivers(map);

            Assert.AreEqual(noted, Logged(UNFINISHED_JUNCTION).Any(entry => entry.Level == LogLevel.Info));
        }

        [TestMethod]
        public void Rivers_JunctionBelowAnotherJunction_IsNoted()
        {
            var map = Map();
            var above = Neighbour(map, Centre(map), UP);
            PaintRiver(map, Centre(map), DOWN_RIGHT, DOWN_LEFT);
            PaintRiver(map, above, UP_RIGHT, UP_LEFT);
            Centre(map).RiverEdgeMask |= Edge(UP);
            above.RiverEdgeMask       |= Edge(DOWN);

            Assert.IsTrue(ValidateRivers(map));
            Assert.AreEqual(2, Logged(UNFINISHED_JUNCTION).Count);
        }

        [DataTestMethod]
        [DataRow(1, false)]
        [DataRow(2, true)]
        [DataRow(4, true)]
        [DataRow(5, false)]
        public void Rivers_ShortRiver_IsNotedWithoutFailing(int length, bool noted)
        {
            var map = Map();
            for (var row = 10; row < 10 + length; ++row)
            {
                HexAt(map, 10, row).IsRiver = true;
            }
            map.CalculateRiverEdgeMasks();
            if (length == 1)
            {
                HexAt(map, 10, 10).RiverEdgeMask = 1 << UP;
            }

            Assert.IsTrue(ValidateRivers(map));
            Assert.AreEqual(noted ? 1 : 0, Logged(SHORT_RIVER).Count);
        }

        [TestMethod]
        public void Towns_OpenGround_Passes()
        {
            var map = Map();
            PaintTown(map, Centre(map));

            Assert.IsTrue(ValidateTownSlots(map));
        }

        [TestMethod]
        public void Towns_BeachTouchingATownWithoutAPort_Fails()
        {
            var map = Map();
            PaintTown(map, Centre(map));
            OutsideTown(map, Centre(map), UP).IsBeach = true;

            Assert.IsFalse(ValidateTownSlots(map));
            AssertLogged(BEACH_AT_TOWN, LogLevel.Warning);
        }

        [TestMethod]
        public void Towns_BeachTouchingATownWithAPort_IsAllowed()
        {
            var map = Map();
            PaintTown(map, Centre(map));
            Neighbour(map, Centre(map), DOWN).TownSlotIndex = Hex.PORT_SLOT_INDEX;
            OutsideTown(map, Centre(map), UP).IsBeach       = true;

            ValidateTownSlots(map);

            Assert.AreEqual(0, Logged(BEACH_AT_TOWN).Count);
        }

        [TestMethod]
        public void Towns_ObstacleOnOneSide_Passes()
        {
            var map = Map();
            PaintTown(map, Centre(map));
            OutsideTown(map, Centre(map), UP).IsPassable = false;

            Assert.IsTrue(ValidateTownSlots(map));
        }

        [TestMethod]
        public void Towns_ObstaclesOnTwoSides_Fails()
        {
            var map = Map();
            PaintTown(map, Centre(map));
            BlockUpAndDown(map, Centre(map));

            Assert.IsFalse(ValidateTownSlots(map));
            AssertLogged(NO_BANNER, LogLevel.Warning);
        }

        [DataTestMethod]
        [DataRow(0, true)]
        [DataRow(1, false)]
        public void Towns_DetachedObstacleInTheSecondRing_FailsUnlessItIsAtACorner(int sideways, bool passes)
        {
            var map = Map();
            PaintTown(map, Centre(map));
            var hex = Neighbour(map, OutsideTown(map, Centre(map), UP), UP);
            for (var step = 0; step < sideways; ++step)
            {
                hex = Neighbour(map, hex, DOWN_RIGHT);
            }
            hex.IsPassable = false;

            Assert.AreEqual(passes, ValidateTownSlots(map));
        }

        [TestMethod]
        public void Towns_TouchingTownsOfTwoRegions_AreBothChecked()
        {
            var map    = Map();
            var second = HexAt(map, 18, 15);
            PaintTown(map, HexAt(map, 15, 15));
            PaintTown(map, second, regionId: 1);
            BlockUpAndDown(map, second);

            ValidateTownSlots(map);

            Assert.AreEqual(1, Logged(NO_BANNER).Count(entry => entry.Message.Contains("land_b")));
        }

        [TestMethod]
        public void OtherGames_AreNotChecked()
        {
            var map = Map("troy");
            PaintTown(map, Centre(map));
            BlockUpAndDown(map, Centre(map));
            OutsideTown(map, Centre(map), UP).IsBeach = true;
            HexAt(map, 3, 3).IsRiver = true;
            HexAt(map, 3, 4).IsRiver = true;
            map.CalculateRiverEdgeMasks();

            Assert.IsTrue(ValidateTownSlots(map));
            Assert.IsTrue(ValidateRivers(map));
            Assert.AreEqual(0, _log.Count(entry => entry.Message.Contains(BEACH_AT_TOWN) || entry.Message.Contains(NO_BANNER) || entry.Message.Contains(SHORT_RIVER)));
        }

        [DataTestMethod]
        [DataRow("three_kingdoms")]
        [DataRow("attila")]
        public void TownSlots_PortHexWithoutARegion_DoesNotThrow(string game)
        {
            var map  = Map(game);
            var port = Centre(map);
            port.RegionId      = Hex.INVALID_REGION_INDEX;
            port.TownSlotIndex = Hex.PORT_SLOT_INDEX;
            port.IsTownSprawl  = true;

            Assert.IsFalse(ValidateTownSlots(map));
        }

        private static MapHexFile Map(string game = "three_kingdoms")
        {
            var map = MapHexHarness.BuildGrid(SIZE, SIZE, hex => hex.RegionId = 0);
            MapHexHarness.SetProperty(map, nameof(MapHexFile.GameName), game);
            return map;
        }

        private static Hex HexAt(MapHexFile map, int column, int row) => map.HexData[row * (int)map.MapWidth + column];

        private static Hex Centre(MapHexFile map) => HexAt(map, 15, 15);

        private static Hex Neighbour(MapHexFile map, Hex hex, int dir) => map.HexData[map.GetNeighbourIndex(hex, (ushort)dir)];

        private static Hex OutsideTown(MapHexFile map, Hex centre, int dir) => Neighbour(map, Neighbour(map, centre, dir), dir);

        private static byte Edge(int dir) => (byte)(1 << dir);

        private static int Opposite(int dir) => HexGridUtility.InverseDir((ushort)dir);

        /// <summary>
        /// Paints a river from <paramref name="centre"/>, long enough on every arm not to count as a short one.
        /// </summary>
        private static void PaintRiver(MapHexFile map, Hex centre, params int[] arms)
        {
            centre.IsRiver = true;
            foreach (var arm in arms)
            {
                var hex = centre;
                for (var step = 0; step < 5; ++step)
                {
                    var next = Neighbour(map, hex, arm);
                    next.IsRiver        = true;
                    hex.RiverEdgeMask  |= Edge(arm);
                    next.RiverEdgeMask |= Edge(Opposite(arm));
                    hex = next;
                }
            }
        }

        private static void PaintRoad(MapHexFile map, Hex centre, params int[] arms)
        {
            centre.IsRoad = true;
            foreach (var arm in arms)
            {
                var next = Neighbour(map, centre, arm);
                next.IsRoad = true;
                centre.RoadEdgeMask |= Edge(arm);
                next.RoadEdgeMask   |= Edge(Opposite(arm));
            }
        }

        private static void PaintTown(MapHexFile map, Hex centre, int regionId = 0)
        {
            foreach (var hex in Enumerable.Range(0, HexGridUtility.NEIGHBOURS_COUNT).Select(dir => Neighbour(map, centre, dir)).Append(centre))
            {
                hex.TownSlotIndex = Hex.MAIN_SLOT_INDEX;
                hex.IsTownSprawl  = true;
                hex.RegionId      = regionId;
            }
        }

        private static void BlockUpAndDown(MapHexFile map, Hex townCentre)
        {
            OutsideTown(map, townCentre, UP).IsPassable   = false;
            OutsideTown(map, townCentre, DOWN).IsPassable = false;
        }

        private static bool ValidateRivers(MapHexFile map) => RiversValidator.Validate(ProjectOf(map));

        private static bool ValidateTownSlots(MapHexFile map) => TownSlotsValidator.Validate(ProjectOf(map));

        private static Project ProjectOf(MapHexFile map)
        {
            var project = (Project)FormatterServices.GetUninitializedObject(typeof(Project));
            MapHexHarness.SetProperty(project, nameof(Project.MapHexFile), map);
            return project;
        }

        private List<(string Message, LogLevel Level)> Logged(string text) => _log.Where(entry => entry.Message.Contains(text)).ToList();

        private void AssertLogged(string text, LogLevel level)
        {
            var entries = Logged(text);
            Assert.AreNotEqual(0, entries.Count, $"Nothing was logged with '{text}'.");
            Assert.IsTrue(entries.All(entry => entry.Level == level));
        }
    }
}
