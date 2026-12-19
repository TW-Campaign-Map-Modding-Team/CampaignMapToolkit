using System.Collections.Generic;
using System.Linq;

namespace CAIME
{
    /// <summary>
    /// One database row a swatch can be made from: its key, and for regions and ground types
    /// whether it is a sea entry.
    /// </summary>
    public sealed class DatabaseSwatchEntry
    {
        public string Key   { get; }
        public bool   IsSea { get; }

        public DatabaseSwatchEntry(string key, bool isSea)
        {
            Key   = key;
            IsSea = isSea;
        }
    }

    /// <summary>
    /// Brings swatches from the database into a map: what the database offers for a layer, what the
    /// map already has, and adding or removing one. Only ever reads the database; the map's swatch
    /// lists are what change. Shared by the CLI's fill-swatches and the editor's Database Importer
    /// window.
    /// </summary>
    public static class DatabaseSwatches
    {
        /// <summary>The layers whose swatches are named after database rows.</summary>
        public static readonly LayerType[] Layers =
        {
            LayerType.Regions,
            LayerType.GroundTypes,
            LayerType.Climates,
            LayerType.Attritions,
            LayerType.AreasOfInterest,
        };

        /// <summary>
        /// The database rows for a layer: regions and areas of interest for this campaign map only,
        /// the rest game-wide.
        /// </summary>
        public static List<DatabaseSwatchEntry> Entries(DatabaseViewModel database, LayerType layer)
        {
            switch (layer)
            {
                case LayerType.Regions:
                    return Select(database.CachedRegions, r => new DatabaseSwatchEntry(r.Key, r.IsSea));
                case LayerType.GroundTypes:
                    return Select(database.CachedGroundTypes, g => new DatabaseSwatchEntry(g.Key, g.IsSea));
                case LayerType.Climates:
                    return Select(database.CachedClimates, c => new DatabaseSwatchEntry(c.Key, false));
                case LayerType.Attritions:
                    return Select(database.CachedAttritions, a => new DatabaseSwatchEntry(a.Key, false));
                case LayerType.AreasOfInterest:
                    return Select(database.CachedAreasOfInterest, a => new DatabaseSwatchEntry(a.Key, false));
            }

            return new List<DatabaseSwatchEntry>();
        }

        /// <summary>
        /// The table that ties a layer's entries to a campaign map, for the layers whose
        /// <see cref="Entries"/> are this map's only (regions and areas of interest); null for the rest.
        /// </summary>
        public static string AssociationTable(LayerType layer)
        {
            switch (layer)
            {
                case LayerType.Regions:         return Constants.TABLE_CAMPAIGN_MAP_REGIONS;
                case LayerType.AreasOfInterest: return Constants.TABLE_CAMPAIGN_MAP_AREAS_OF_INTEREST;
            }

            return null;
        }

        /// <summary>
        /// Every database row for a layer, whichever map it is on: the whole <c>regions</c> table, and
        /// every map's areas of interest. The other layers are game-wide anyway, so this is
        /// <see cref="Entries"/>. Only this map's regions say whether they are sea; the rest read as land.
        /// </summary>
        public static List<DatabaseSwatchEntry> AllEntries(DatabaseViewModel database, LayerType layer)
        {
            switch (layer)
            {
                case LayerType.Regions:
                    return Select(database.CachedAllRegions, r => new DatabaseSwatchEntry(r.Key, r.IsSea));
                case LayerType.AreasOfInterest:
                    return Select(database.CachedAllAreasOfInterest, a => new DatabaseSwatchEntry(a.Key, false));
            }

            return Entries(database, layer);
        }

        /// <summary>The swatches the map has for a layer, land before sea.</summary>
        public static List<DatabaseSwatchEntry> MapEntries(MapHexFile map, LayerType layer)
        {
            switch (layer)
            {
                case LayerType.Regions:         return LandThenSea(map.LandRegions, map.SeaRegions);
                case LayerType.GroundTypes:     return LandThenSea(map.LandGroundTypes, map.SeaGroundTypes);
                case LayerType.Climates:        return LandThenSea(map.Climates, null);
                case LayerType.Attritions:      return LandThenSea(map.Attritions, null);
                case LayerType.AreasOfInterest: return LandThenSea(map.AreasOfInterest, null);
            }

            return new List<DatabaseSwatchEntry>();
        }

        /// <summary>How many hexes are painted with each of the layer's swatches, by key.</summary>
        public static Dictionary<string, int> HexCounts(MapHexFile map, LayerType layer)
        {
            var names  = MapEntries(map, layer).Select(e => e.Key).ToList();
            var counts = new int[names.Count];

            for (int hexIndex = 0; hexIndex < map.Capacity; ++hexIndex)
            {
                var index = SwatchIndex(map.HexData[hexIndex], layer);
                if (index >= 0 && index < counts.Length)
                {
                    ++counts[index];
                }
            }

            var result = new Dictionary<string, int>();
            for (int i = 0; i < names.Count; ++i)
            {
                result[names[i]] = counts[i];
            }

            return result;
        }

        /// <summary>Adds a swatch to the map. False if it could not be added.</summary>
        public static bool Add(MapHexEditor editor, LayerType layer, string key, bool isSea)
        {
            switch (layer)
            {
                case LayerType.Regions:         return editor.CreateNewRegion(key, isSea)     != Hex.INVALID_REGION_INDEX;
                case LayerType.GroundTypes:     return editor.CreateNewGroundType(key, isSea) != Hex.INVALID_GROUND_TYPE_INDEX;
                case LayerType.Climates:        return editor.CreateNewClimate(key)           != Hex.INVALID_CLIMATE_INDEX;
                case LayerType.Attritions:      return editor.CreateNewAttrition(key)         != Hex.INVALID_ATTRITION_INDEX;
                case LayerType.AreasOfInterest: return editor.CreateNewAreaOfInterest(key)    != Hex.INVALID_AREA_OF_INT_INDEX;
            }

            return false;
        }

        /// <summary>
        /// Removes a swatch from the map. Hexes painted with it are left with none. False if the map
        /// has no such swatch.
        /// </summary>
        public static bool Remove(MapHexEditor editor, LayerType layer, string key)
        {
            switch (layer)
            {
                case LayerType.Regions:         return editor.DeleteRegion(key);
                case LayerType.GroundTypes:     return editor.DeleteGroundType(key);
                case LayerType.Climates:        return editor.DeleteClimate(key);
                case LayerType.Attritions:      return editor.DeleteAttrition(key);
                case LayerType.AreasOfInterest: return editor.DeleteAreaOfInterest(key);
            }

            return false;
        }

        private static int SwatchIndex(Hex hex, LayerType layer)
        {
            switch (layer)
            {
                case LayerType.Regions:         return hex.RegionId;
                case LayerType.GroundTypes:     return hex.GroundTypeIndex;
                case LayerType.Climates:        return hex.ClimateIndex;
                case LayerType.Attritions:      return hex.AttritionIndex;
                case LayerType.AreasOfInterest: return hex.InterestIndex;
            }

            return -1;
        }

        private static List<DatabaseSwatchEntry> Select<T>(List<T> rows, System.Func<T, DatabaseSwatchEntry> entry)
        {
            return rows == null ? new List<DatabaseSwatchEntry>() : rows.Select(entry).ToList();
        }

        private static List<DatabaseSwatchEntry> LandThenSea(IEnumerable<string> land, IEnumerable<string> sea)
        {
            var entries = land.Select(key => new DatabaseSwatchEntry(key, false)).ToList();
            if (sea != null)
            {
                entries.AddRange(sea.Select(key => new DatabaseSwatchEntry(key, true)));
            }

            return entries;
        }
    }
}
