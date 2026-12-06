using System;
using System.Collections.Generic;
using System.Linq;
using CAIME.Classes.Importers;

namespace CAIME.Exporters
{
    /// <summary>The campaign_map_playable_areas values map_data.esf is built from.</summary>
    public sealed class MapDataTheatre
    {
        /// <summary>The playable area's index, which map_data.esf stores as the theatre's name.</summary>
        public string   Index   { get; set; }

        /// <summary>The playable area's maxx: the x of the last column of hexes.</summary>
        public float    MaxX    { get; set; }

        /// <summary>
        /// The playable area's maxy, for the games that store it as given (Rome II, see
        /// <see cref="RomeIIMapDataWriter"/>). Left null, the top edge of the hex grid is used, as
        /// every other game's builder does.
        /// </summary>
        public float?   MaxY    { get; set; }
    }

    /// <summary>A region's hex rectangle and hex count.</summary>
    public sealed class MapDataHexBounds
    {
        public int MinColumn    { get; set; } = int.MaxValue;
        public int MinRow       { get; set; } = int.MaxValue;
        public int MaxColumn    { get; set; } = int.MinValue;
        public int MaxRow       { get; set; } = int.MinValue;
        public int HexCount     { get; set; }
    }

    /// <summary>
    /// What every game's map_data.esf derives from a map.hex the same way: the grid, world
    /// geometry, areas, region links and bounds. Each game's writer lays these out in its own format.
    /// </summary>
    public sealed class MapDataModel
    {
        public MapHexFile           Map             { get; }
        public MapDataTheatre       Theatre         { get; }
        public MapDataGrid          Grid            { get; }
        public MapDataGeometry      Geometry        { get; }
        public MapDataAreas         Areas           { get; }
        public bool[]               PassableSea     { get; }
        public MapDataRegionLinks   Links           { get; }
        /// <summary>
        /// The regions, in the order the map is saved in (<see cref="MapHexFile.SavedRegionOrder"/>),
        /// which map_data.esf copies. Every region number in the model counts in this order: the
        /// land list followed by the sea list, except on a Pharaoh Dynasties map, whose combined
        /// list mixes the two.
        /// </summary>
        public List<string>         RegionNames     { get; }

        /// <summary>Each hex's region, numbered as in <see cref="RegionNames"/>; -1 for none.</summary>
        public int[]                HexRegions      { get; }

        public MapDataHexBounds[]   RegionBounds    { get; }

        /// <summary>The campaign mask whose copy of the regions this is; null for a game without masks.</summary>
        public MapDataMask          Mask            { get; }

        public int RegionCount => RegionNames.Count;

        public MapDataModel(MapHexFile map, MapDataTheatre theatre, MapDataRadiusRounding rounding = MapDataRadiusRounding.TwoThirdsPerColumn, MapDataMask mask = null)
        {
            Map         = map;
            Theatre     = theatre;
            Mask        = mask;

            // The map's region numbers count the land list then the sea list; this is where each
            // of them goes.
            _savedOrder = map.SavedRegionIndices();
            var place   = map.SavedRegionPlaces();

            RegionNames = _savedOrder.Select(map.GetRegionName).ToList();
            HexRegions  = map.HexData.Select(hex => hex.RegionId < place.Length ? MapHexFile.SavedRegionPlace(place, hex.RegionId) : -1).ToArray();

            CheckEveryHexHasARegion();

            Grid            = new MapDataGrid((int)map.MapWidth, (int)map.MapHeight);
            Geometry        = new MapDataGeometry(theatre.MaxX, map.MapWidth, map.MapHeight, rounding, theatre.MaxY);
            Areas           = new MapDataAreas(map, HexRegions, Grid, Geometry, RegionCount, mask);
            PassableSea     = FindPassableSea();
            Links           = new MapDataRegionLinks(HexRegions, Grid, Areas, PassableSea);
            RegionBounds    = FindRegionBounds();
        }

        // Each region's number in the map's land-then-sea count, by its number here.
        private readonly List<int> _savedOrder;

        /// <summary>Whether the region is in the map's land list rather than its sea list.</summary>
        public bool IsLandRegion(int region) => _savedOrder[region] < Map.LandRegions.Count;

        /// <summary>
        /// A region's world rectangle is the union of its areas' rectangles, not the rectangle of
        /// its own hex bounds: they differ when every area of a region spans a single column.
        /// </summary>
        public void RegionWorldBounds(int region, out float minX, out float minY, out float maxX, out float maxY)
        {
            minX = minY = float.MaxValue;
            maxX = maxY = float.MinValue;

            foreach (int areaId in Areas.RegionAreas[region])
            {
                var area = Areas.Areas[areaId];
                Geometry.Bounds(area.MinColumn, area.MinRow, area.MaxColumn, area.MaxRow, out float areaMinX, out float areaMinY, out float areaMaxX, out float areaMaxY);

                minX = Math.Min(minX, areaMinX);
                minY = Math.Min(minY, areaMinY);
                maxX = Math.Max(maxX, areaMaxX);
                maxY = Math.Max(maxY, areaMaxY);
            }
        }

        /// <summary>A region past the end of map.hex's colour list gets <see cref="MapDataContents.UnassignedColour"/>.</summary>
        public uint[] RegionColours()
        {
            var landThenSea = ColoursFor(Map.LandRegions.Count, Map.ColoursLand.Colours)
                .Concat(ColoursFor(Map.SeaRegions.Count, Map.ColoursSea.Colours))
                .ToArray();

            return _savedOrder.Select(number => landThenSea[number]).ToArray();
        }

        private static IEnumerable<uint> ColoursFor(int regionCount, int[] colours)
        {
            for (int region = 0; region < regionCount; ++region)
            {
                yield return region < colours.Length ? unchecked((uint)colours[region]) : MapDataContents.UnassignedColour;
            }
        }

        private void CheckEveryHexHasARegion()
        {
            int unassigned = HexRegions.Count(region => region < 0);
            if (unassigned > 0)
            {
                throw new InvalidOperationException($"{unassigned} hexes have no region. Paint a region on every hex before processing map_data.esf.");
            }
        }

        /// <summary>
        /// The regions' sea flags: set when a region's first area that is not impassable, in
        /// row-major order of the areas' first hexes, is sea or bridge. Every game's Assembly Kit
        /// builder does this, so a land region whose sea comes after its land keeps the flag clear.
        /// </summary>
        private bool[] FindPassableSea()
        {
            var passableSea = new bool[RegionCount];
            var decided     = new bool[RegionCount];

            foreach (var area in Areas.Areas)
            {
                if (decided[area.Region] == false && area.Type != MapDataAreaType.Impassable)
                {
                    passableSea[area.Region]    = area.Type == MapDataAreaType.Sea || area.Type == MapDataAreaType.Bridge;
                    decided[area.Region]        = true;
                }
            }

            return passableSea;
        }

        private MapDataHexBounds[] FindRegionBounds()
        {
            var bounds = new MapDataHexBounds[RegionCount];
            for (int region = 0; region < RegionCount; ++region)
            {
                bounds[region] = new MapDataHexBounds();
            }

            for (int hexIndex = 0; hexIndex < Grid.HexCount; ++hexIndex)
            {
                var b       = bounds[HexRegions[hexIndex]];
                int column  = Grid.Column(hexIndex);
                int row     = Grid.Row(hexIndex);

                b.MinColumn = Math.Min(b.MinColumn, column);
                b.MinRow    = Math.Min(b.MinRow, row);
                b.MaxColumn = Math.Max(b.MaxColumn, column);
                b.MaxRow    = Math.Max(b.MaxRow, row);
                ++b.HexCount;
            }

            return bounds;
        }
    }
}
