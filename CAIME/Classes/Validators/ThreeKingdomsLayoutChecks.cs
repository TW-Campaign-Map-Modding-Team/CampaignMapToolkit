using System;
using System.Collections.Generic;
using System.Linq;

namespace CAIME.Validators
{
    /// <summary>
    /// Layouts map.hex can hold but Three Kingdoms shows or plays wrongly. Every method returns false when it
    /// found something that should fail the validation.
    /// </summary>
    internal sealed class ThreeKingdomsLayoutChecks
    {
        private const int SHORTEST_RIVER = 5; //3k_dlc07_main_map has no shorter river

        private const int EVENLY_SPREAD_ARMS_WITH_UP   = 0b010101;
        private const int EVENLY_SPREAD_ARMS_WITH_DOWN = 0b101010;
        private const int UP                           = 0;
        private const int DOWN                         = 3;

        private readonly MapHexFile _map;

        private ThreeKingdomsLayoutChecks(MapHexFile map)
        {
            _map = map;
        }

        public static bool ValidateRivers(MapHexFile map)
        {
            return AppliesTo(map) == false || new ThreeKingdomsLayoutChecks(map).ValidateRivers();
        }

        public static bool ValidateTowns(MapHexFile map)
        {
            return AppliesTo(map) == false || new ThreeKingdomsLayoutChecks(map).ValidateTowns();
        }

        private static bool AppliesTo(MapHexFile map) => map.GameName == "three_kingdoms";

        private bool ValidateRivers()
        {
            var passed = true;

            foreach (var hex in _map.HexData.Where(hex => hex.IsRiver))
            {
                if (hex.IsRoad && CrossesRoadStraight(hex) == false)
                {
                    LoggerViewModel.Log($"Rivers validation: Hex({hex.Q}, {hex.R}) holds a river and a road that do not cross straight; no tile fits both, so the river may be cut there.", LogLevel.Warning);
                    passed = false;
                }

                if (MayShowUnfinishedJunction(hex))
                {
                    LoggerViewModel.Log($"Rivers validation: Hex({hex.Q}, {hex.R}) is a river junction whose vertical arm leads straight into another junction or a road; the game may show it without water (allowed, but check it in game).", LogLevel.Info);
                }
            }

            //A single river hex is already reported as isolated by RiversValidator.
            foreach (var river in ConnectedGroups(hex => hex.IsRiver, (hex, nbr) => true).Where(river => river.Count > 1 && river.Count < SHORTEST_RIVER))
            {
                LoggerViewModel.Log($"Rivers validation: Hex({river[0].Q}, {river[0].R}) starts a river of only {river.Count} hexes (allowed, but maybe a mistake).", LogLevel.Info);
            }

            return passed;
        }

        private bool ValidateTowns()
        {
            var passed = true;

            foreach (var town in ConnectedGroups(hex => hex.IsLand && hex.TownSlotIndex != Hex.INVALID_SLOT_INDEX, (hex, nbr) => hex.RegionId == nbr.RegionId))
            {
                if (HasPort(town) == false)
                {
                    foreach (var beach in BeachesTouching(town))
                    {
                        LoggerViewModel.Log($"Town Slot validation: Hex({beach.Q}, {beach.R}) is a beach touching a town without a port; the game may crash when an army lands there.", LogLevel.Warning);
                        passed = false;
                    }
                }

                if (town.Any(hex => hex.TownSlotIndex != Hex.PORT_SLOT_INDEX) && HasRoomForZoneOfControl(town) == false)
                {
                    LoggerViewModel.Log($"Town Slot validation: Hex({town[0].Q}, {town[0].R}) belongs to a town ({_map.GetRegionName(town[0].RegionId) ?? "no region"}) with separate groups of obstacles in the two rings around it; the game may give it no banner and no zone of control.", LogLevel.Warning);
                    passed = false;
                }
            }

            return passed;
        }

        //The edge masks decide this rather than the neighbouring road hexes: 3k_dlc07_main_map has a proper crossing
        //tile at (634, 638), beside a road hex that does not connect to it.
        private static bool CrossesRoadStraight(Hex hex)
        {
            for (var dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT / 2; ++dir)
            {
                if (hex.RiverEdgeMask == (Edge(dir) | Edge(dir + 3)))
                {
                    return HasRoadEdge(hex, dir) == false
                        && HasRoadEdge(hex, dir + 3) == false
                        && HasRoadEdge(hex, dir + 1) != HasRoadEdge(hex, dir + 2)
                        && HasRoadEdge(hex, dir + 4) != HasRoadEdge(hex, dir + 5);
                }
            }

            return false;
        }

        //CA left the tile river\junction1_mirror without a water mesh. The game can only need it where the junction's
        //vertical arm meets a tile that was placed earlier: another junction, or a road crossing.
        private bool MayShowUnfinishedJunction(Hex hex)
        {
            if (hex.RiverEdgeMask != EVENLY_SPREAD_ARMS_WITH_UP && hex.RiverEdgeMask != EVENLY_SPREAD_ARMS_WITH_DOWN)
            {
                return false;
            }

            var next = NeighbourOrNull(hex, hex.RiverEdgeMask == EVENLY_SPREAD_ARMS_WITH_UP ? UP : DOWN);
            return next is null == false
                && (next.IsRoad || HexGridUtility.GetNumBitsSetInEdgeMask(next.RiverEdgeMask) >= 3);
        }

        private bool HasPort(List<Hex> town)
        {
            return town.Any(hex => hex.TownSlotIndex == Hex.PORT_SLOT_INDEX)
                || town.SelectMany(Neighbours).Any(hex => hex.IsSea && hex.TownSlotIndex == Hex.PORT_SLOT_INDEX);
        }

        private IEnumerable<Hex> BeachesTouching(List<Hex> town)
        {
            return town.SelectMany(Neighbours)
                .Where(hex => hex.IsBeach && hex.IsLand && hex.TownSlotIndex == Hex.INVALID_SLOT_INDEX)
                .Distinct();
        }

        /// <summary>
        /// The open hexes of the first ring must form one stretch, and an obstacle in the second ring must join one in
        /// the first. A second-ring obstacle behind a single first-ring hex is harmless: 3k_dlc07_main_map has several.
        /// </summary>
        private bool HasRoomForZoneOfControl(List<Hex> town)
        {
            var footprint  = new HashSet<Hex>(town);
            var firstRing  = RingAround(footprint, footprint);
            var secondRing = RingAround(firstRing, new HashSet<Hex>(footprint.Concat(firstRing)));

            var openStretches = ConnectedGroups(hex => firstRing.Contains(hex) && IsObstacle(hex) == false, (hex, nbr) => true, firstRing);
            if (openStretches.Count() != 1)
            {
                return false;
            }

            return secondRing
                .Where(IsObstacle)
                .Select(hex => Neighbours(hex).Where(firstRing.Contains).ToList())
                .All(inFirstRing => inFirstRing.Count < 2 || inFirstRing.Any(IsObstacle));
        }

        private HashSet<Hex> RingAround(HashSet<Hex> inner, HashSet<Hex> excluded)
        {
            return new HashSet<Hex>(inner.SelectMany(Neighbours).Where(hex => excluded.Contains(hex) == false));
        }

        private static bool IsObstacle(Hex hex) => hex.IsRiver || hex.IsImpassable || hex.IsSea || hex.IsCoast;

        private IEnumerable<List<Hex>> ConnectedGroups(Func<Hex, bool> belongs, Func<Hex, Hex, bool> connects)
        {
            return ConnectedGroups(belongs, connects, _map.HexData);
        }

        private IEnumerable<List<Hex>> ConnectedGroups(Func<Hex, bool> belongs, Func<Hex, Hex, bool> connects, IEnumerable<Hex> candidates)
        {
            var visited = new HashSet<int>();

            foreach (var start in candidates)
            {
                if (belongs(start) == false || visited.Add(start.Index) == false)
                {
                    continue;
                }

                var group = new List<Hex> { start };
                for (var next = 0; next < group.Count; ++next)
                {
                    var hex = group[next];
                    group.AddRange(Neighbours(hex).Where(nbr => belongs(nbr) && connects(hex, nbr) && visited.Add(nbr.Index)));
                }

                yield return group;
            }
        }

        private static int Edge(int dir) => 1 << (dir % HexGridUtility.NEIGHBOURS_COUNT);

        private static bool HasRoadEdge(Hex hex, int dir) => (hex.RoadEdgeMask & Edge(dir)) != 0;

        private IEnumerable<Hex> Neighbours(Hex hex)
        {
            for (var dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
            {
                var nbr = NeighbourOrNull(hex, dir);
                if (nbr is null == false)
                {
                    yield return nbr;
                }
            }
        }

        private Hex NeighbourOrNull(Hex hex, int dir)
        {
            var nbrIndex = _map.GetNeighbourIndex(hex, (ushort)dir);
            return nbrIndex == -1 ? null : _map.HexData[nbrIndex];
        }
    }
}
