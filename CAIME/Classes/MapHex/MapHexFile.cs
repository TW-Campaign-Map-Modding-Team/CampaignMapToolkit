using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using Force.Crc32;

namespace CAIME
{
    public enum HexType : byte
    {
        Land = 0,
        Sea,
        Impassable,
        Beach,
        SettlementLand,
        BridgeCliff,
        River,
        SettlementBeach,
        SettlementSea,
        SettlementRiver
    }

    public class LayerChangedEventArgs : RoutedEventArgs
    {
        public LayerType LayerType { get; private set; }

        public LayerChangedEventArgs(LayerType layerType)
        {
            LayerType = layerType;
        }
    }

    public delegate void LayerChangedEventHandler(object sender, LayerChangedEventArgs e);

    public class MapHexFile
    {
        private readonly static DateTime    UNIX_BASE               = new DateTime(1970, 1, 1, 0, 0, 0, 0);
        private const int                   BASE_LAND_COLOURS_COUNT = 290;
        private const int                   BASE_SEA_COLOURS_COUNT  = 289;

        // In-app minor version for Pharaoh Dynasties maps. On disk they are 0x14 like Warhammer 3,
        // but they store regions in a single combined array preceded by a region type array, and
        // have no Areas of Interest. Vanilla Pharaoh maps are plain 0x12 and need no marker.
        public const int                    FAKE_DYNASTIES_MINOR_VER = 0xFF;

        // On-disk minor version a Pharaoh Dynasties map is written with.
        private const int                   DYNASTIES_MINOR_VER      = 0x14;

        private bool isDirty;
        public bool IsDirty
        {
            get
            {
                return isDirty || ColoursLand.IsDirty || ColoursSea.IsDirty;
            }
        }

        // Edge masks (road/river/trade-route/region) are authored data: when a map is loaded
        // they are read verbatim from the .hex (ReadHexData16) and cannot always be reproduced
        // exactly by recomputation (e.g. road/river triangle chords are paint-order dependent).
        // The masks are therefore preserved unless the user actually edits the layer:
        //  - a "...NeedRecalculation" flag requests a FULL rebuild (set by the layer importer);
        //  - a "...DirtyHexes" set requests an INCREMENTAL rebuild of just the changed hexes and
        //    their neighbours (populated by the swatches), so authored masks elsewhere survive.
        // Static because swatches are shared, MapHexFile-less singletons and the editor is
        // single-document. All reset on Load / new map.
        public static bool RoadMasksNeedRecalculation   { get; set; }
        public static bool RiverMasksNeedRecalculation  { get; set; }
        public static bool RegionMasksNeedRecalculation { get; set; }
        public static bool TradeMasksNeedRecalculation  { get; set; }

        public static readonly HashSet<int> RoadDirtyHexes   = new HashSet<int>();
        public static readonly HashSet<int> RiverDirtyHexes  = new HashSet<int>();
        public static readonly HashSet<int> RegionDirtyHexes = new HashSet<int>();
        public static readonly HashSet<int> TradeDirtyHexes  = new HashSet<int>();

        // Monotonic counters stamped onto a hex (Hex.RoadPaintSeq/RiverPaintSeq) when it is
        // painted, so triangle resolution follows paint order. Reset on Load/new map.
        public static int RoadPaintCounter  { get; set; }
        public static int RiverPaintCounter { get; set; }

        private static void ResetMaskEditState()
        {
            RoadMasksNeedRecalculation   = false;
            RiverMasksNeedRecalculation  = false;
            RegionMasksNeedRecalculation = false;
            TradeMasksNeedRecalculation  = false;
            RoadDirtyHexes.Clear();
            RiverDirtyHexes.Clear();
            RegionDirtyHexes.Clear();
            TradeDirtyHexes.Clear();
            RoadPaintCounter  = 0;
            RiverPaintCounter = 0;
        }

        public readonly static int          MAX_HEX_COUNT           = 731520;

        // Widths of the per-hex fields that index a list. Each stores the index + 1 (0 = none), so a
        // list can hold at most (1 << bits) - 1 entries that hexes can use. The Area of Interest
        // field's width depends on the game, see AreaOfInterestIndexBits.
        public const int                    REGION_INDEX_BITS           = 13;
        public const int                    ATTRITION_INDEX_BITS        = 5;
        public const int                    CLIMATE_INDEX_BITS          = 7;

        public int                          MajorFileVersion        { get; private set; }
        public int                          MinorFileVersion        { get; private set; }

        /// <summary>
        /// When the file was last saved, in Unix seconds (0x12 and later; 0 before). Three
        /// Kingdoms' map_data.esf records it as MAP_FILE_VALIDATION.
        /// </summary>
        public ulong                        Timestamp               { get; private set; }

        public string                       GameName                { get; private set; }

        /// <summary>
        /// Whether the database numbers this map's regions: Pharaoh's campaign_map_regions, and only
        /// Pharaoh's, has an <c>index</c> column giving each region's place in map.hex (base Pharaoh
        /// and Dynasties alike). CAIME never writes the database, so after a region change the
        /// modder renumbers the column, and the Regions validator warns until they have.
        /// </summary>
        public bool                         RegionsNumberedByDatabase => GameName == "phar";

        /// <summary>
        /// Whether this map keeps its regions in the order they are in, never sorting them. True for
        /// Pharaoh Dynasties maps (the combined region list), whose own maps are not in alphabetical
        /// order: a new region goes at the end, a renamed one keeps its place, a deleted one drops
        /// out. Every other map, base Pharaoh's included, lists its land regions, then its sea
        /// regions, each in alphabetical (ordinal) order as CA's files do, and CAIME keeps it that
        /// way (see <see cref="SortRegions"/>).
        /// </summary>
        public bool                         KeepsRegionOrder        => MinorFileVersion == FAKE_DYNASTIES_MINOR_VER;
        public string                       CampaignMapName         { get; private set; }

        public ColoursContainer             ColoursLand             { get; private set; }
        public ColoursContainer             ColoursSea              { get; private set; }

        public uint                         MapWidth                { get; private set; }
        public uint                         MapHeight               { get; private set; }
        public uint                         Capacity                { get; private set; }

        public Hex[]                        HexData                 { get; private set; }

        public List<string>                 LandRegions             { get; private set; }
        public List<string>                 SeaRegions              { get; private set; }

        /// <summary>
        /// Whether each of the map's regions is sea, by key: the database's "regions.is_sea", whichever
        /// source it is read from. The map, not the database, decides which regions are land and sea,
        /// as the Assembly Kit's builder does.
        /// </summary>
        public IReadOnlyDictionary<string, bool> GetIsSeaByRegion()
        {
            var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            foreach (var region in LandRegions ?? Enumerable.Empty<string>())
            {
                result[region] = false;
            }

            foreach (var region in SeaRegions ?? Enumerable.Empty<string>())
            {
                result[region] = true;
            }

            return result;
        }
        public List<string>                 LandGroundTypes         { get; private set; }
        public List<string>                 SeaGroundTypes          { get; private set; }
        public List<string>                 Climates                { get; private set; }
        public List<string>                 Attritions              { get; private set; }
        public List<string>                 AreasOfInterest         { get; private set; }

        private Dictionary<int, int>        RegionIndexRemapTable;

        /// <summary>The campaign masks, the unnamed one first. Only map.hex versions 0x12 and 0x14 store them.</summary>
        public List<CampaignMask>           CampaignMasks           { get; private set; } = new List<CampaignMask> { new CampaignMask(string.Empty) };

        /// <summary>
        /// The order the combined region list is written in, for the games that store one (Pharaoh
        /// Dynasties); null for the rest. It starts as the file's own order and follows renames.
        /// On save, regions removed since are skipped, and regions added since go at the end, land
        /// then sea, each in the order they were added (see <see cref="SavedRegionOrder"/>). Only a
        /// save of the project itself fixes their places: auto-saves and backups write the same
        /// order but leave the new regions free to move.
        /// </summary>
        public List<string>                 CombinedRegionOrder     { get; private set; }

        public LayerChangedEventHandler     OnLayerChanged;

        public MapHexFile()
        {
            isDirty                         = false;
            MajorFileVersion                = 0;
            MinorFileVersion                = 0;
            Timestamp                       = 0;
        }

        private void AppendChecksum(string mapBinPath, string mapHexPath)
        {
            var inputData   = File.ReadAllBytes(mapBinPath);
            var outputData  = new byte[inputData.Length + 4];

            Array.Copy(inputData, 0, outputData, 0, inputData.Length);
            Crc32Algorithm.ComputeAndWriteToEnd(outputData);

            // Write to a temp file and swap it in, so a failure mid-write cannot
            // destroy an existing .hex.
            var tmpPath = mapHexPath + ".tmp";
            File.WriteAllBytes(tmpPath, outputData);

            if (File.Exists(mapHexPath))
            {
                File.Replace(tmpPath, mapHexPath, null);
            }
            else
            {
                File.Move(tmpPath, mapHexPath);
            }

            File.Delete(mapBinPath);
        }

        private bool IsSupportedFileVersion(int minorVersion)
        {
            // 0x0D (13) - Rome II
            // 0x0F (15) - Rome II, Attila, Thrones of Britannia
            // 0x12 (18) - WH1, WH2, Troy
            // 0x13 (19) - Three Kingdoms
            // 0x14 (20) - WH3, Pharaoh (in map.hex file)
            // 0xFF (255) - Pharaoh (in the app). Fake minor version used for Pharaoh maps that differ from WH3 maps by storing regions in a combined array and by storing region type array in front of it. Also doesn't have Areas of Interest.

            return minorVersion == 0x0D || minorVersion == 0x0F || minorVersion == 0x12 || minorVersion == 0x13 || minorVersion == 0x14 || minorVersion == FAKE_DYNASTIES_MINOR_VER;
        }

        public bool Load(string mapHexPath)
        {
            if (mapHexPath == null || mapHexPath.Length == 0)
            {
                return false;
            }

            // Authored masks are about to be read verbatim - preserve them until the user
            // actually edits the relevant layer.
            ResetMaskEditState();

            using (var br = new BinaryReader(new FileStream(mapHexPath, FileMode.Open, FileAccess.Read)))
            {
                this.ReadHeader(br);

                if (this.IsSupportedFileVersion(MinorFileVersion) == false)
                {
                    LoggerViewModel.Log($"Unsupported or unknown file version: {MinorFileVersion}", LogLevel.ErrorMessageBox);
                    return false;
                }

                if (MinorFileVersion == FAKE_DYNASTIES_MINOR_VER)
                {
                    var regionTypes     = this.ReadIntArray(br);
                    var combinedRegions = this.ReadStringArray(br);

                    if (regionTypes.Length != combinedRegions.Length)
                    {
                        LoggerViewModel.Log($"Mismatch between region types and combined regions: {regionTypes.Length} != {combinedRegions.Length}", LogLevel.ErrorMessageBox);
                        return false;
                    }

                    LandRegions         = this.GetRegionsFromCombinedList(HexType.Land, regionTypes, combinedRegions);
                    SeaRegions          = this.GetRegionsFromCombinedList(HexType.Sea, regionTypes, combinedRegions);

                    CreateRegionIndexRemapTable(combinedRegions);
                    CombinedRegionOrder = new List<string>(combinedRegions);
                }
                else
                {
                    LandRegions         = new List<string>(this.ReadStringArray(br));
                    SeaRegions          = new List<string>(this.ReadStringArray(br));
                }

                LandGroundTypes         = new List<string>(this.ReadStringArray(br));
                SeaGroundTypes          = new List<string>(this.ReadStringArray(br));
                Climates                = new List<string>(this.ReadStringArray(br));
                Attritions              = new List<string>(this.ReadStringArray(br));

                if (MinorFileVersion == 0x13 || MinorFileVersion == 0x14)
                {
                    AreasOfInterest     = new List<string>(this.ReadStringArray(br));
                }

                if (MinorFileVersion == 0x12 || MinorFileVersion == 0x14 || MinorFileVersion == FAKE_DYNASTIES_MINOR_VER)
                {
                    this.ReadCampaignMaskNames(br);
                }

                var landColours         = this.ReadIntArray(br);
                var seaColours          = this.ReadIntArray(br);

                ColoursLand             = new ColoursContainer(landColours);
                ColoursSea              = new ColoursContainer(seaColours);

                this.ReadHexData(br, MinorFileVersion);

                if (MinorFileVersion == 0x12 || MinorFileVersion == 0x14 || MinorFileVersion == FAKE_DYNASTIES_MINOR_VER)
                {
                    this.ReadCampaignMaskBitmaps(br);
                }
            }

            this.UpdateBridgeCliffs();

            if (KeepsRegionOrder == false && this.SortRegions())
            {
                LoggerViewModel.Log(
                    "This map's regions were not in alphabetical order, as the game's own maps are. " +
                    "CAIME has sorted them; save the map to keep the new order.", LogLevel.Warning);
            }

            return true;
        }

        public bool Save(string filePath, string fileName, bool clearDirtyFlag = true)
        {
            this.UpdateHexTypes();

            // Keep the authored masks that were loaded from the source .hex; only regenerate
            // (fully on import, incrementally on paint) the layers the user actually edited.
            this.EnsureRoadEdgeMasks();
            this.EnsureRiverEdgeMasks();
            this.EnsureRegionEdgeMasks();
            this.EnsureTradeRouteEdgeMasks();

            var mapBinPath = $"{filePath}\\{fileName}.bin";
            var mapHexPath = $"{filePath}\\{fileName}.hex";

            // Region indices are temporarily rewritten into their on-disk (combined) form below.
            // If anything throws in between, the in-memory model must not be left holding them.
            bool holdingCombinedRegionIndices = false;

            try
            {
                using (var bw = new BinaryWriter(new FileStream(mapBinPath, FileMode.Create, FileAccess.Write)))
                {
                    this.WriteHeader(bw, MajorFileVersion, MinorFileVersion, GameName, CampaignMapName);

                    if (MinorFileVersion == FAKE_DYNASTIES_MINOR_VER)
                    {
                        this.RebuildRegionIndexRemapTable();
                        this.WriteCombinedStringArray(bw, LandRegions, SeaRegions);
                        this.SetCombinedRegionIndices();
                        holdingCombinedRegionIndices = true;
                    }
                    else
                    {
                        this.WriteStringArray(bw, LandRegions);
                        this.WriteStringArray(bw, SeaRegions);
                    }

                    this.WriteStringArray(bw, LandGroundTypes);
                    this.WriteStringArray(bw, SeaGroundTypes);
                    this.WriteStringArray(bw, Climates);
                    this.WriteStringArray(bw, Attritions);

                    if (MinorFileVersion == 0x13 || MinorFileVersion == 0x14)
                    {
                        this.WriteStringArray(bw, AreasOfInterest);
                    }

                    if (MinorFileVersion == 0x12 || MinorFileVersion == 0x14 || MinorFileVersion == FAKE_DYNASTIES_MINOR_VER)
                    {
                        this.WriteCampaignMaskNames(bw);
                    }

                    this.WriteIntArray(bw, ColoursLand.Colours);
                    this.WriteIntArray(bw, ColoursSea.Colours);
                    this.WriteHexData(bw, MinorFileVersion, MapWidth, MapHeight, HexData);

                    if (MinorFileVersion == FAKE_DYNASTIES_MINOR_VER)
                    {
                        this.RestoreSeparateRegionIndices();
                        holdingCombinedRegionIndices = false;
                    }

                    if (MinorFileVersion == 0x12 || MinorFileVersion == 0x14 || MinorFileVersion == FAKE_DYNASTIES_MINOR_VER)
                    {
                        this.WriteCampaignMaskBitmaps(bw, MapWidth, MapHeight);
                    }
                }

                this.AppendChecksum(mapBinPath, mapHexPath);
            }
            finally
            {
                if (holdingCombinedRegionIndices)
                {
                    this.RestoreSeparateRegionIndices();
                }

                // Don't leave a stray .bin behind if writing or the checksum swap failed.
                if (File.Exists(mapBinPath))
                {
                    File.Delete(mapBinPath);
                }
            }

            if (clearDirtyFlag)
            {
                isDirty = false;
                ColoursLand.SetDirty(false);
                ColoursSea.SetDirty(false);

                if (MinorFileVersion == FAKE_DYNASTIES_MINOR_VER)
                {
                    CombinedRegionOrder = WrittenCombinedRegionOrder();
                }
            }

            LoggerViewModel.Log($"Saved {fileName}.hex to {filePath}", LogLevel.Info);
            return true;
        }

        public bool ResizeMapHex(uint newWidth, uint newHeight, int newPadRight, int newPadLeft, int newPadTop, int newPadBottom)
        {
            var resizedHexData = CreateEmptyHexData(newWidth, newHeight);
            var sourceHexes    = new int[newWidth * newHeight];

            for (int row = 0; row < newHeight; row++)
            {
                for (int col = 0; col < newWidth; col++)
                {
                    // Calculate the corresponding original array coordinates
                    int originalCol = col - newPadLeft;
                    int originalRow = row - newPadBottom;

                    if (originalCol < 0 || originalCol >= this.MapWidth || originalRow < 0 || originalRow >= this.MapHeight)
                    {
                        // If outside the original array, use the closest existing hex
                        if (originalCol < 0)
                        {
                            originalCol = 0;
                        }
                        else
                        if (originalCol >= this.MapWidth)
                        {
                            originalCol = (int)this.MapWidth - 1;
                        }

                        if (originalRow < 0)
                        {
                            originalRow = 0;
                        }
                        else
                        if (originalRow >= this.MapHeight)
                        {
                            originalRow = (int)this.MapHeight - 1;
                        }
                    }

                    // Copy the value from the original array. Clone the hex: when padding clamps
                    // to an edge hex, the same source hex is used for several target cells, and
                    // sharing one mutable instance between them would alias/corrupt the grid.
                    var hex = this.HexData[originalRow * this.MapWidth + originalCol].Clone();
                    hex.Q = col;
                    hex.R = row;
                    hex.Index = (int)(row * newWidth + col);
                    resizedHexData[row * newWidth + col] = hex;
                    sourceHexes[row * newWidth + col] = (int)(originalRow * this.MapWidth + originalCol);
                }
            }

            foreach (var mask in this.CampaignMasks)
            {
                mask.Resample(sourceHexes, this.MapWidth, newWidth, newHeight);
            }

            this.MapWidth = newWidth;
            this.MapHeight = newHeight;
            this.Capacity = newWidth * newHeight;
            this.HexData = resizedHexData;

            return true;
        }

        #region Hex data update

        public void UpdateHexTypes()
        {
            this.UpdateLandSea();
            this.UpdateCliffs();
            this.UpdateBridgeCliffs();

            for (int hexIndex = 0; hexIndex < Capacity; ++hexIndex)
            {
                var hex = HexData[hexIndex];
                hex.UpdateHexType();
            }
        }

        public void UpdateLandSea()
        {
            for (int hexIndex = 0; hexIndex < Capacity; ++hexIndex)
            {
                var hex = HexData[hexIndex];
                if (hex.RegionId == Hex.INVALID_REGION_INDEX)
                    continue;

                hex.IsSea = this.IsSeaGroundType(hex.GroundTypeIndex);
            }

            isDirty = true;
        }

        public void UpdateCliffs()
        {
            for (int hexIndex = 0; hexIndex < Capacity; ++hexIndex)
            {
                var hex = HexData[hexIndex];

                hex.IsCliff = false;

                if (hex.IsBeach) // || hex.IsImpassable)
                    continue;

                for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                {
                    int nbrIndex = GetNeighbourIndex(hex, dir);
                    if (nbrIndex == -1)
                        continue;

                    var neighbour = HexData[nbrIndex];
                    if (hex.IsLand && neighbour.IsSea)
                    {
                        hex.IsCliff = true;
                        break;
                    }
                }
            }

            isDirty = true;
        }

        private void UpdateBridgeCliffs()
        {
            for (int hexIndex = 0; hexIndex < Capacity; ++hexIndex)
            {
                var hex = HexData[hexIndex];
                hex.IsBridgeCliff = false;

                if (hex.IsSea)
                    continue; // Only land hexes can be Bridge Cliffs

                for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                {
                    int nbrIndex = GetNeighbourIndex(hex, dir);
                    if (nbrIndex == -1)
                        continue;

                    var neighbour = HexData[nbrIndex];
                    if (neighbour.IsSea && neighbour.IsBridge)
                    {
                        hex.IsBridgeCliff = true;
                        break;
                    }
                }
            }
        }

        // Rome II, Attila, and Thrones of Britannia (file format 0x0D/0x0F) store through-town
        // roads as disconnected stubs in their real shipped map data: a town's interior road
        // hexes only connect to each other when the town's road network has a single entrance.
        // Verified against real game data - Attila's main_attila_map: single-exit interior
        // edges are 11/11 connected, multi-exit ones are 0/3. Newer formats (WH1/WH2/Troy/3K/
        // WH3/Pharaoh) keep interior roads fully connected like anywhere else on the map -
        // Warhammer 3's wh3_main_combi_map_5: multi-exit interior edges are 1524/1583 (96%)
        // connected - so this only applies to the older format.
        private bool UsesDisconnectedTownInteriorRoads => MinorFileVersion == 0x0D || MinorFileVersion == 0x0F;

        /// <summary>
        /// Deadend answers for town-interior road components, valid for the duration of one mask
        /// pass. The answer is a property of the whole component, but the callers ask once per
        /// (road hex, direction), so it is cached for every member the search walks.
        /// </summary>
        private Dictionary<int, bool> _townRoadDeadendCache;

        private bool IsTownRoadDeadend(int startHexIndex)
        {
            var startHex = HexData[startHexIndex];
            if (startHex.IsRoad == false || startHex.TownSlotIndex != Hex.MAIN_SLOT_INDEX)
            {
                return false;
            }

            if (_townRoadDeadendCache != null && _townRoadDeadendCache.TryGetValue(startHexIndex, out bool cached))
            {
                return cached;
            }

            var endpoints = new HashSet<int>();
            var component = new List<int>();
            var visited = new HashSet<int>();
            var queue = new Queue<int>();

            queue.Enqueue(startHexIndex);
            visited.Add(startHexIndex);

            while (queue.Count > 0)
            {
                var hexIndex = queue.Dequeue();
                var hex = HexData[hexIndex];

                if (hex.TownSlotIndex != Hex.MAIN_SLOT_INDEX)
                {
                    endpoints.Add(hexIndex);
                    continue;
                }

                component.Add(hexIndex);

                for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                {
                    int nbrIndex = GetNeighbourIndex(hex, dir);
                    if (nbrIndex == -1)
                    {
                        continue;
                    }

                    if (visited.Contains(nbrIndex))
                    {
                        continue;
                    }

                    visited.Add(nbrIndex);

                    var nbr = HexData[nbrIndex];
                    if (nbr.IsRoad)
                    {
                        queue.Enqueue(nbrIndex);
                    }
                }
            }

            bool isDeadend = endpoints.Count == 1;

            if (_townRoadDeadendCache != null)
            {
                foreach (var hexIndex in component)
                {
                    _townRoadDeadendCache[hexIndex] = isDeadend;
                }
            }

            return isDeadend;
        }

        public void CalculateRoadEdgeMasks()
        {
            // The road network does not change during the pass, so deadend answers can be cached.
            _townRoadDeadendCache = new Dictionary<int, bool>();
            try
            {
                CalculateRoadEdgeMasksCore();
            }
            finally
            {
                _townRoadDeadendCache = null;
            }
        }

        private void CalculateRoadEdgeMasksCore()
        {
            // Zero every mask up-front so triangle prevention can read the masks that
            // accumulate as hexes are processed.
            for (int i = 0; i < Capacity; ++i)
            {
                HexData[i].RoadEdgeMask = 0;
            }

            // Process road hexes in paint order (RoadPaintSeq): loaded/unpainted hexes
            // (seq 0) first, then painted hexes in the order they were painted. The
            // earlier-painted hex of a triangle becomes the apex and the chord the later
            // paint would have used to close the loop is dropped - this is the paint-order
            // dependent triangle resolution the original game data exhibits.
            foreach (int hexIndex in GetMaskProcessingOrder(isRoad: true))
            {
                var hex = HexData[hexIndex];

                var bordersBridge = false;
                for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                {
                    int nbrIndex = GetNeighbourIndex(hex, dir);
                    if (nbrIndex == -1)
                    {
                        continue;
                    }

                    var nbr = HexData[nbrIndex];
                    if (nbr.IsRoad)
                    {
                        if (UsesDisconnectedTownInteriorRoads && hex.TownSlotIndex == Hex.MAIN_SLOT_INDEX && nbr.TownSlotIndex == Hex.MAIN_SLOT_INDEX)
                        {
                            if (IsTownRoadDeadend(hexIndex) == false)
                            {
                                continue;
                            }
                        }

                        // Skip edges that would close a triangle (3 mutually-connected hexes).
                        if (WouldCloseTriangle(hexIndex, nbrIndex, dir, isRoad: true))
                        {
                            continue;
                        }

                        hex.RoadEdgeMask |= (byte)(1 << dir);
                        nbr.RoadEdgeMask |= (byte)(1 << HexGridUtility.InverseDir(dir));
                    }
                    else
                    if (nbr.IsBridge)
                    {
                        bordersBridge = true;
                    }
                }

                // For deadends that are connected by a bridge
                if (bordersBridge && HexGridUtility.GetNumBitsSetInEdgeMask(hex.RoadEdgeMask) == 1)
                {
                    var dir = (ushort)HexGridUtility.GetDirFromEdgeMask(hex.RoadEdgeMask);
                    var invDir = HexGridUtility.InverseDir(dir);
                    hex.RoadEdgeMask |= (byte)(1 << invDir);
                }
            }

            isDirty = true;
        }

        public void CalculateRiverEdgeMasks()
        {
            // Zero every mask up-front so triangle prevention can read the masks that
            // accumulate as hexes are processed.
            for (int i = 0; i < Capacity; ++i)
            {
                HexData[i].RiverEdgeMask = 0;
            }

            // Process river hexes in paint order (see CalculateRoadEdgeMasks for the rationale).
            foreach (int hexIndex in GetMaskProcessingOrder(isRoad: false))
            {
                var hex = HexData[hexIndex];

                for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                {
                    int nbrIndex = GetNeighbourIndex(hex, dir);
                    if (nbrIndex == -1)
                    {
                        continue;
                    }

                    var nbr = HexData[nbrIndex];
                    if (nbr.IsRiver)
                    {
                        // Skip edges that would close a triangle (3 mutually-connected hexes).
                        if (WouldCloseTriangle(hexIndex, nbrIndex, dir, isRoad: false))
                        {
                            continue;
                        }

                        hex.RiverEdgeMask |= (byte)(1 << dir);
                        nbr.RiverEdgeMask |= (byte)(1 << HexGridUtility.InverseDir(dir));
                    }
                }
            }

            isDirty = true;
        }

        /// <summary>
        /// Returns road/river hex indices ordered by paint sequence (loaded/unpainted hexes
        /// first, then painted hexes in paint order), so triangle resolution follows the
        /// order in which the roads/rivers were painted.
        /// </summary>
        private List<int> GetMaskProcessingOrder(bool isRoad)
        {
            var hexes = new List<int>();
            for (int i = 0; i < Capacity; ++i)
            {
                if (isRoad ? HexData[i].IsRoad : HexData[i].IsRiver)
                {
                    hexes.Add(i);
                }
            }

            hexes.Sort((a, b) =>
            {
                int seqA = isRoad ? HexData[a].RoadPaintSeq : HexData[a].RiverPaintSeq;
                int seqB = isRoad ? HexData[b].RoadPaintSeq : HexData[b].RiverPaintSeq;
                return seqA != seqB ? seqA.CompareTo(seqB) : a.CompareTo(b);
            });

            return hexes;
        }

        /// <summary>
        /// True if connecting <paramref name="hexIndex"/> to <paramref name="nbrIndex"/> would
        /// close a triangle, i.e. they already share a connected common neighbour. Used to drop
        /// exactly one chord per triangle; processing in paint order decides which one.
        /// </summary>
        private bool WouldCloseTriangle(int hexIndex, int nbrIndex, ushort dir, bool isRoad)
        {
            var hex = HexData[hexIndex];

            // The two hexes that share the hex<->nbr edge sit at dir-1 and dir+1 from hex.
            var flankDirs = new ushort[] { (ushort)((dir + 5) % 6), (ushort)((dir + 1) % 6) };
            foreach (var commonDir in flankDirs)
            {
                int commonIndex = GetNeighbourIndex(hex, commonDir);
                if (commonIndex == -1)
                {
                    continue;
                }

                var common = HexData[commonIndex];
                var commonMask = isRoad ? common.RoadEdgeMask : common.RiverEdgeMask;
                var hexMask = isRoad ? hex.RoadEdgeMask : hex.RiverEdgeMask;

                // hex must already be connected to the common hex...
                if ((hexMask & (1 << commonDir)) == 0)
                {
                    continue;
                }

                // ...and the common hex already connected to nbr - that closes the triangle.
                for (ushort d = 0; d < HexGridUtility.NEIGHBOURS_COUNT; ++d)
                {
                    if ((commonMask & (1 << d)) == 0)
                    {
                        continue;
                    }
                    if (GetNeighbourIndex(common, d) == nbrIndex)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public void CalculateRegionEdgeMasks()
        {
            for (int hexIndex = 0; hexIndex < Capacity; ++hexIndex)
            {
                var hex = HexData[hexIndex];
                hex.RegionEdgeMask = 0; //Zero the mask first

                if (hex.IsBorder == false)
                    continue;

                for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                {
                    int nbrIndex = GetNeighbourIndex(hex, dir);
                    if (nbrIndex == -1)
                        continue;

                    var nbr = HexData[nbrIndex];
                    if (nbr.IsBorder && hex.RegionId != nbr.RegionId)
                    {
                        hex.RegionEdgeMask |= (byte)(1 << dir);
                    }
                }
            }

            isDirty = true;
        }

        public void CalculateTradeRouteEdgeMasks()
        {
            for (int hexIndex = 0; hexIndex < Capacity; ++hexIndex)
            {
                var hex = HexData[hexIndex];
                hex.TradeRouteMask = 0; ; //Zero the mask first

                if (hex.IsTradeRoute == false)
                    continue;

                byte mask = 0;
                for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                {
                    int nbrIndex = GetNeighbourIndex(hex, dir);
                    if (nbrIndex == -1)
                        continue;

                    var nbr = HexData[nbrIndex];
                    if (nbr.IsTradeRoute)
                        mask |= (byte)(1 << dir);
                }

                hex.TradeRouteMask = mask;
            }

            isDirty = true;
        }

        #endregion

        #region Edge mask refresh (preserve authored masks unless edited)

        public void EnsureRoadEdgeMasks()
        {
            if (RoadMasksNeedRecalculation)
            {
                CalculateRoadEdgeMasks();
                RoadMasksNeedRecalculation = false;
                RoadDirtyHexes.Clear();
            }
            else if (RoadDirtyHexes.Count > 0)
            {
                UpdateConnectivityMasksIncremental(RoadDirtyHexes, isRoad: true);
                RoadDirtyHexes.Clear();
            }
        }

        public void EnsureRiverEdgeMasks()
        {
            if (RiverMasksNeedRecalculation)
            {
                CalculateRiverEdgeMasks();
                RiverMasksNeedRecalculation = false;
                RiverDirtyHexes.Clear();
            }
            else if (RiverDirtyHexes.Count > 0)
            {
                UpdateConnectivityMasksIncremental(RiverDirtyHexes, isRoad: false);
                RiverDirtyHexes.Clear();
            }
        }

        public void EnsureRegionEdgeMasks()
        {
            if (RegionMasksNeedRecalculation)
            {
                CalculateRegionEdgeMasks();
                RegionMasksNeedRecalculation = false;
                RegionDirtyHexes.Clear();
            }
            else if (RegionDirtyHexes.Count > 0)
            {
                UpdateRegionMasksIncremental(RegionDirtyHexes);
                RegionDirtyHexes.Clear();
            }
        }

        public void EnsureTradeRouteEdgeMasks()
        {
            if (TradeMasksNeedRecalculation)
            {
                CalculateTradeRouteEdgeMasks();
                TradeMasksNeedRecalculation = false;
                TradeDirtyHexes.Clear();
            }
            else if (TradeDirtyHexes.Count > 0)
            {
                UpdateTradeRouteMasksIncremental(TradeDirtyHexes);
                TradeDirtyHexes.Clear();
            }
        }

        private HashSet<int> CollectAffected(IEnumerable<int> dirtyHexes)
        {
            // The masks that can change are those of the edited hexes plus their neighbours.
            var affected = new HashSet<int>();
            foreach (var h in dirtyHexes)
            {
                if (h < 0 || h >= Capacity)
                {
                    continue;
                }

                affected.Add(h);
                var hex = HexData[h];
                for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                {
                    int nbrIndex = GetNeighbourIndex(hex, dir);
                    if (nbrIndex != -1)
                    {
                        affected.Add(nbrIndex);
                    }
                }
            }
            return affected;
        }

        /// <summary>
        /// Rebuilds road/river masks for the edited hexes and their neighbours only, leaving
        /// authored masks elsewhere untouched. Triangle resolution still follows paint order.
        /// </summary>
        private void UpdateConnectivityMasksIncremental(IEnumerable<int> dirtyHexes, bool isRoad)
        {
            // The road network does not change during the pass, so deadend answers can be cached.
            _townRoadDeadendCache = isRoad ? new Dictionary<int, bool>() : null;
            try
            {
                UpdateConnectivityMasksIncrementalCore(dirtyHexes, isRoad);
            }
            finally
            {
                _townRoadDeadendCache = null;
            }
        }

        private void UpdateConnectivityMasksIncrementalCore(IEnumerable<int> dirtyHexes, bool isRoad)
        {
            var affected = CollectAffected(dirtyHexes);

            // 1. Clear the affected hexes' masks and the reciprocal bits pointing back at them
            //    (so edges removed by an erase, including on the region boundary, disappear).
            foreach (var h in affected)
            {
                var hex = HexData[h];
                for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                {
                    int nbrIndex = GetNeighbourIndex(hex, dir);
                    if (nbrIndex == -1)
                    {
                        continue;
                    }

                    var invBit = (byte)(1 << HexGridUtility.InverseDir(dir));
                    if (isRoad)
                    {
                        HexData[nbrIndex].RoadEdgeMask &= (byte)~invBit;
                    }
                    else
                    {
                        HexData[nbrIndex].RiverEdgeMask &= (byte)~invBit;
                    }
                }

                if (isRoad)
                {
                    hex.RoadEdgeMask = 0;
                }
                else
                {
                    hex.RiverEdgeMask = 0;
                }
            }

            // 2. Re-derive the affected member hexes in paint order.
            var order = new List<int>();
            foreach (var h in affected)
            {
                if (isRoad ? HexData[h].IsRoad : HexData[h].IsRiver)
                {
                    order.Add(h);
                }
            }
            order.Sort((a, b) =>
            {
                int seqA = isRoad ? HexData[a].RoadPaintSeq : HexData[a].RiverPaintSeq;
                int seqB = isRoad ? HexData[b].RoadPaintSeq : HexData[b].RiverPaintSeq;
                return seqA != seqB ? seqA.CompareTo(seqB) : a.CompareTo(b);
            });

            foreach (var hexIndex in order)
            {
                var hex = HexData[hexIndex];
                var bordersBridge = false;
                for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                {
                    int nbrIndex = GetNeighbourIndex(hex, dir);
                    if (nbrIndex == -1)
                    {
                        continue;
                    }

                    var nbr = HexData[nbrIndex];
                    if (isRoad ? nbr.IsRoad : nbr.IsRiver)
                    {
                        if (isRoad && UsesDisconnectedTownInteriorRoads && hex.TownSlotIndex == Hex.MAIN_SLOT_INDEX && nbr.TownSlotIndex == Hex.MAIN_SLOT_INDEX)
                        {
                            if (IsTownRoadDeadend(hexIndex) == false)
                            {
                                continue;
                            }
                        }

                        if (WouldCloseTriangle(hexIndex, nbrIndex, dir, isRoad))
                        {
                            continue;
                        }

                        if (isRoad)
                        {
                            hex.RoadEdgeMask |= (byte)(1 << dir);
                            nbr.RoadEdgeMask |= (byte)(1 << HexGridUtility.InverseDir(dir));
                        }
                        else
                        {
                            hex.RiverEdgeMask |= (byte)(1 << dir);
                            nbr.RiverEdgeMask |= (byte)(1 << HexGridUtility.InverseDir(dir));
                        }
                    }
                    else
                    if (isRoad && nbr.IsBridge)
                    {
                        bordersBridge = true;
                    }
                }

                if (isRoad && bordersBridge && HexGridUtility.GetNumBitsSetInEdgeMask(hex.RoadEdgeMask) == 1)
                {
                    var dir = (ushort)HexGridUtility.GetDirFromEdgeMask(hex.RoadEdgeMask);
                    var invDir = HexGridUtility.InverseDir(dir);
                    hex.RoadEdgeMask |= (byte)(1 << invDir);
                }
            }

            isDirty = true;
        }

        /// <summary>
        /// Region edge masks are independent per hex (a border edge towards a different region),
        /// so each affected hex is simply re-derived from its current neighbours.
        /// </summary>
        private void UpdateRegionMasksIncremental(IEnumerable<int> dirtyHexes)
        {
            foreach (var h in CollectAffected(dirtyHexes))
            {
                var hex = HexData[h];
                byte mask = 0;
                if (hex.IsBorder)
                {
                    for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                    {
                        int nbrIndex = GetNeighbourIndex(hex, dir);
                        if (nbrIndex == -1)
                        {
                            continue;
                        }

                        var nbr = HexData[nbrIndex];
                        if (nbr.IsBorder && hex.RegionId != nbr.RegionId)
                        {
                            mask |= (byte)(1 << dir);
                        }
                    }
                }
                hex.RegionEdgeMask = mask;
            }

            isDirty = true;
        }

        /// <summary>
        /// Trade-route masks are independent per hex (an edge towards an adjacent trade route),
        /// so each affected hex is simply re-derived from its current neighbours.
        /// </summary>
        private void UpdateTradeRouteMasksIncremental(IEnumerable<int> dirtyHexes)
        {
            foreach (var h in CollectAffected(dirtyHexes))
            {
                var hex = HexData[h];
                byte mask = 0;
                if (hex.IsTradeRoute)
                {
                    for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
                    {
                        int nbrIndex = GetNeighbourIndex(hex, dir);
                        if (nbrIndex == -1)
                        {
                            continue;
                        }

                        if (HexData[nbrIndex].IsTradeRoute)
                        {
                            mask |= (byte)(1 << dir);
                        }
                    }
                }
                hex.TradeRouteMask = mask;
            }

            isDirty = true;
        }

        #endregion

        #region Static methods

        private static Hex[] CreateEmptyHexData(uint width, uint height)
        {
            var hexData = new Hex[width * height];

            for (int row = 0; row < height; ++row)
            {
                for (int col = 0; col < width; ++col)
                {
                    var index = (int)(row * width + col);
                    var hex = new Hex(col, row, index);
                    hexData[index] = hex;
                }
            }

            return hexData;
        }

        public static MapHexFile CreateMapHex(string filePath, string fileName, string gameName, string campaignMapName, uint width, uint height, int version)
        {
            var file                    = new MapHexFile();

            ResetMaskEditState();

            var mapBinPath              = $"{filePath}/{fileName}.bin";
            var mapHexPath              = $"{filePath}/{fileName}.hex";

            using (var bw = new BinaryWriter(new FileStream(mapBinPath, FileMode.Create, FileAccess.Write)))
            {
                file.LandRegions        = new List<string>();
                file.SeaRegions         = new List<string>();
                file.LandGroundTypes    = new List<string>();
                file.SeaGroundTypes     = new List<string>();
                file.Climates           = new List<string>();
                file.Attritions         = new List<string>();

                file.MajorFileVersion   = 0;
                file.MinorFileVersion   = version;
                file.GameName           = gameName;
                file.CampaignMapName    = campaignMapName;

                if (file.GameName == "phar" && file.MinorFileVersion == DYNASTIES_MINOR_VER)
                {
                    file.MinorFileVersion = FAKE_DYNASTIES_MINOR_VER;
                }

                file.WriteHeader(bw, 0, file.MinorFileVersion, file.GameName, file.CampaignMapName);

                file.WriteStringArray(bw, file.LandRegions);
                file.WriteStringArray(bw, file.SeaRegions);
                file.WriteStringArray(bw, file.LandGroundTypes);
                file.WriteStringArray(bw, file.SeaGroundTypes);
                file.WriteStringArray(bw, file.Climates);
                file.WriteStringArray(bw, file.Attritions);

                if (file.MinorFileVersion == 0x13 || file.MinorFileVersion == 0x14)
                {
                    file.AreasOfInterest = new List<string>();
                    file.WriteStringArray(bw, file.AreasOfInterest);
                }

                if (file.MinorFileVersion == 0x12 || file.MinorFileVersion == 0x14 || file.MinorFileVersion == FAKE_DYNASTIES_MINOR_VER)
                {
                    file.WriteCampaignMaskNames(bw);
                }

                file.ColoursLand        = new ColoursContainer(GenerateLandColours());
                file.ColoursSea         = new ColoursContainer(GenerateSeaColours());

                file.WriteIntArray(bw, file.ColoursLand.Colours);
                file.WriteIntArray(bw, file.ColoursSea.Colours);
                
                file.MapWidth           = width;
                file.MapHeight          = height;
                file.Capacity           = width * height;
                file.HexData            = CreateEmptyHexData(width, height);

                file.WriteHexData(bw, file.MinorFileVersion, file.MapWidth, file.MapHeight, file.HexData);

                if (file.MinorFileVersion == 0x12 || file.MinorFileVersion == 0x14 || file.MinorFileVersion == FAKE_DYNASTIES_MINOR_VER)
                {
                    file.WriteCampaignMaskBitmaps(bw, file.MapWidth, file.MapHeight);
                }
            }

            file.AppendChecksum(mapBinPath, mapHexPath);
            file.UpdateHexTypes();

            return file;
        }

        /// <summary>
        /// One generator for all region colours. A fresh Random() per call is seeded from
        /// Environment.TickCount on .NET Framework, so calls within the same ~15 ms tick return
        /// identical colours - which made CreateNewRegion's retry loop regenerate the same
        /// rejected colour until the tick advanced.
        /// </summary>
        private static readonly Random ColourRandom = new Random();

        public static int[] GenerateLandColours(int count = BASE_LAND_COLOURS_COUNT)
        {
            var _random = ColourRandom;
            var colours = new int[count];

            for (int i = 0; i < count; ++i)
            {
                byte r = (byte)_random.Next(0, 255);
                byte g = (byte)_random.Next(0, 255);
                byte b = (byte)_random.Next(0, (r + g) / 2); //Prevents blue from being too prominant

                colours[i] = Utility.ToRgba(r, g, b);
            }

            return colours;
        }

        public static int[] GenerateSeaColours(int count = BASE_SEA_COLOURS_COUNT)
        {
            var _random = ColourRandom;
            var colours = new int[count];

            for (int i = 0; i < count; ++i)
            {
                byte b = (byte)_random.Next(128, 255);
                byte g = (byte)_random.Next(0, (int)(b * 0.9));
                byte r = (byte)_random.Next(0, (int)(b * 0.9)-g);

                colours[i] = Utility.ToRgba(r, g, b);
            }

            return colours;
        }

        #endregion

        #region Helpers
        public string GetRegionName(int regionIndex)
        {
            if (regionIndex < 0 || regionIndex >= LandRegions.Count + SeaRegions.Count)
            {
                return null;
            }

            if (regionIndex < LandRegions.Count)
            {
                return LandRegions[regionIndex];
            }
            else
            {
                return SeaRegions[regionIndex - LandRegions.Count];
            }
        }

        public string GetGroundTypeName(int groundTypeIndex)
        {
            if (groundTypeIndex == Hex.INVALID_GROUND_TYPE_INDEX)
            {
                return null;
            }

            if (groundTypeIndex < LandGroundTypes.Count)
            {
                return LandGroundTypes[groundTypeIndex];
            }
            else
            {
                return SeaGroundTypes[groundTypeIndex - LandGroundTypes.Count];
            }
        }

        public string GetAttritionName(int attritionIndex)
        {
            if (attritionIndex == Hex.INVALID_ATTRITION_INDEX)
            {
                return null;
            }

            return Attritions[attritionIndex];
        }

        public string GetClimateName(int climateIndex)
        {
            if (climateIndex == Hex.INVALID_CLIMATE_INDEX)
            {
                return null;
            }

            return Climates[climateIndex];
        }
        public string GetAreaOfInterestName(int areaOfInterestIndex)
        {
            if (areaOfInterestIndex == Hex.INVALID_AREA_OF_INT_INDEX)
            {
                return null;
            }

            return AreasOfInterest[areaOfInterestIndex];
        }

        private void CreateRegionIndexRemapTable(string[] combinedRegions)
        {
            if (RegionIndexRemapTable != null)
            {
                LoggerViewModel.Log("MapHexFile.CreateIndexRemapTable RegionIndexRemapTable is not null.", LogLevel.Warning);
            }

            RegionIndexRemapTable = new Dictionary<int, int>();

            for (int i = 0; i < combinedRegions.Length; ++i)
            {
                var region = combinedRegions[i];

                int remappedIndex = LandRegions.IndexOf(region);
                if (remappedIndex == -1)
                {
                    int seaIndex = SeaRegions.IndexOf(region);
                    if (seaIndex == -1)
                    {
                        // A -1 sea lookup plus LandRegions.Count would produce a valid-looking
                        // wrong index; map missing regions to INVALID instead.
                        LoggerViewModel.Log($"MapHexFile.CreateIndexRemapTable Region '{region}' is in neither the land nor the sea region list.", LogLevel.Warning);
                        remappedIndex = Hex.INVALID_REGION_INDEX;
                    }
                    else
                    {
                        remappedIndex = seaIndex + LandRegions.Count;
                    }
                }

                RegionIndexRemapTable[i] = remappedIndex;
            }

            LoggerViewModel.Log("MapHexFile.CreateIndexRemapTable Successfuly created a region index remap table.", LogLevel.Info);
        }

        private void SetCombinedRegionIndices()
        {
            var reverseRegionIndexRemapTable = new Dictionary<int, int>();

            foreach (var kvp in RegionIndexRemapTable)
            {
                reverseRegionIndexRemapTable[kvp.Value] = kvp.Key;
            }

            RemapRegionIndices(reverseRegionIndexRemapTable);
        }

        private void RestoreSeparateRegionIndices()
        {
            RemapRegionIndices(RegionIndexRemapTable);
        }

        /// <summary>
        /// Rewrites every hex's region index through <paramref name="remapTable"/>. A hex referencing
        /// an index the table does not cover is left unassigned rather than throwing, and reported
        /// once for the whole map.
        /// </summary>
        private void RemapRegionIndices(Dictionary<int, int> remapTable)
        {
            int unmapped = 0;

            foreach (var hex in HexData)
            {
                if (hex.RegionId == Hex.INVALID_REGION_INDEX)
                {
                    continue;
                }

                if (remapTable.TryGetValue(hex.RegionId, out int remappedIndex))
                {
                    hex.RegionId = remappedIndex;
                }
                else
                {
                    ++unmapped;
                    hex.RegionId = Hex.INVALID_REGION_INDEX;
                }
            }

            if (unmapped > 0)
            {
                LoggerViewModel.Log($"MapHexFile: {unmapped} hex(es) reference a region index outside the region list; they have been left unassigned.", LogLevel.Warning);
            }
        }
        #endregion

        #region Hex utility

        public Hex GetHex(int hexIndex)
        {
            return HexData[hexIndex];
        }

        public int GetHexIndex(Hex hex)
        {
            return HexGridUtility.IndexFromCoords(hex.R, hex.Q, (int)MapWidth);
        }

        public Hex GetNeighbour(Hex hex, ushort direction)
        {
            int nbrIndex = GetNeighbourIndex(hex, direction);
            return nbrIndex == -1 ? null : HexData[nbrIndex];
        }

        public Hex GetNeighbour(int hexIndex, ushort direction)
        {
            return GetNeighbour(HexData[hexIndex], direction);
        }

        public int GetNeighbourIndex(int hexIndex, ushort direction)
        {
            return GetNeighbourIndex(HexData[hexIndex], direction);
        }

        /// <summary>
        /// Index of the neighbour in <paramref name="direction"/>, or -1 when it falls off the map.
        /// Allocation-free: the whole editor and every validator walks neighbours through here.
        /// </summary>
        public int GetNeighbourIndex(Hex hex, ushort direction)
        {
            return HexGridUtility.GetNeighbourIndexFast(hex, direction, (int)MapWidth, (int)MapHeight);
        }

        #endregion

        #region Write helpers

        private void WriteAsciiString(BinaryWriter bw, string str)
        {
            bw.Write(str.Length);
            bw.Write(Encoding.ASCII.GetBytes(str));
        }

        private void WriteHeader(BinaryWriter bw, int majorVersion, int minorVersion, string gameName, string campaignMapName)
        {
            if (minorVersion == FAKE_DYNASTIES_MINOR_VER)
            {
                minorVersion = DYNASTIES_MINOR_VER;
            }

            bw.Write(majorVersion);
            bw.Write(minorVersion);

            if (minorVersion >= 0x12)
            {
                Timestamp = (ulong)DateTime.Now.Subtract(UNIX_BASE).TotalSeconds;
                bw.Write(Timestamp);
            }

            this.WriteAsciiString(bw, gameName);
            this.WriteAsciiString(bw, campaignMapName);
        }

        private void WriteStringArray(BinaryWriter bw, List<string> array)
        {
            bw.Write(array.Count);
            foreach (var item in array)
            {
                bw.Write(item.Length);
                bw.Write(Encoding.ASCII.GetBytes(item));
            }
        }

        /// <summary>
        /// The order the next save writes the regions in, as indices into the land list followed by
        /// the sea list. On maps that store a combined list (<see cref="CombinedRegionOrder"/>), the
        /// regions it names that are still on the map come first, each once, then the regions added
        /// since, land then sea; on the rest, the land list followed by the sea list.
        /// </summary>
        public List<int> SavedRegionIndices()
        {
            // A map built in code may have no region lists yet: it then has no regions to order.
            int totalCount = (LandRegions?.Count ?? 0) + (SeaRegions?.Count ?? 0);
            var order      = new List<int>(totalCount);
            var placed     = new HashSet<int>();

            if (CombinedRegionOrder != null)
            {
                var indexByName = new Dictionary<string, int>(totalCount);
                for (int i = 0; i < totalCount; i++)
                {
                    indexByName[GetRegionName(i)] = i;
                }

                // Regions removed from the map are skipped, and a name listed twice must not give
                // one region two places (and push another out).
                foreach (var name in CombinedRegionOrder)
                {
                    if (indexByName.TryGetValue(name, out int index) && placed.Add(index))
                    {
                        order.Add(index);
                    }
                }
            }

            for (int index = 0; index < totalCount; index++)
            {
                if (placed.Contains(index) == false)
                {
                    order.Add(index);
                }
            }

            return order;
        }

        /// <summary>
        /// Each region's place in the order the next save writes them, by its index in the land
        /// list followed by the sea list (a hex's <see cref="Hex.RegionId"/>): the number
        /// map_data.esf and dynamic_resources.esf give it.
        /// </summary>
        public int[] SavedRegionPlaces()
        {
            var order  = SavedRegionIndices();
            var places = new int[order.Count];
            for (int place = 0; place < order.Count; ++place)
            {
                places[order[place]] = place;
            }

            return places;
        }

        /// <summary>
        /// <paramref name="regionId"/>'s number in the processed files: its place in
        /// <paramref name="places"/> (from <see cref="SavedRegionPlaces"/>), or itself when it is
        /// not a region, such as -1 for none.
        /// </summary>
        public static int SavedRegionPlace(int[] places, int regionId)
        {
            return regionId >= 0 && regionId < places.Length ? places[regionId] : regionId;
        }

        /// <summary>The region keys in the order the next save writes them (see <see cref="SavedRegionIndices"/>).</summary>
        public List<string> SavedRegionOrder()
        {
            return SavedRegionIndices().Select(GetRegionName).ToList();
        }

        private void RebuildRegionIndexRemapTable()
        {
            var order    = SavedRegionIndices();
            var newTable = new Dictionary<int, int>(order.Count);

            for (int combIdx = 0; combIdx < order.Count; combIdx++)
            {
                newTable[combIdx] = order[combIdx];
            }

            RegionIndexRemapTable = newTable;
        }

        // The combined list as the last save wrote it, from RegionIndexRemapTable.
        private List<string> WrittenCombinedRegionOrder()
        {
            var order = new List<string>(RegionIndexRemapTable.Count);
            for (int combIdx = 0; combIdx < RegionIndexRemapTable.Count; ++combIdx)
            {
                order.Add(GetRegionName(RegionIndexRemapTable[combIdx]));
            }

            return order;
        }

        /// <summary>
        /// Keeps a renamed region's place in <see cref="CombinedRegionOrder"/>. A region deleted
        /// since the last save may still hold a place under <paramref name="newName"/>; the renamed
        /// region's own place wins.
        /// </summary>
        public void RenameInCombinedRegionOrder(string oldName, string newName)
        {
            if (CombinedRegionOrder == null || oldName == newName || CombinedRegionOrder.Contains(oldName) == false)
            {
                return;
            }

            CombinedRegionOrder.RemoveAll(name => name == newName);
            CombinedRegionOrder[CombinedRegionOrder.IndexOf(oldName)] = newName;
        }

        /// <summary>
        /// Sorts the land regions and the sea regions each into alphabetical (ordinal) order, taking
        /// every hex and every colour along, so each hex stays in its region. Returns whether any
        /// region moved. Never used on maps that keep their order (<see cref="KeepsRegionOrder"/>).
        /// </summary>
        public bool SortRegions()
        {
            var landPlaces = SortedPlaces(LandRegions);
            var seaPlaces  = SortedPlaces(SeaRegions);

            if (landPlaces == null && seaPlaces == null)
            {
                return false;
            }

            int landCount = LandRegions.Count;
            var newIndex  = new int[landCount + SeaRegions.Count];

            for (int i = 0; i < landCount; ++i)
            {
                newIndex[i] = landPlaces?[i] ?? i;
            }

            for (int i = 0; i < SeaRegions.Count; ++i)
            {
                newIndex[landCount + i] = landCount + (seaPlaces?[i] ?? i);
            }

            Reorder(LandRegions, ColoursLand, landPlaces);
            Reorder(SeaRegions, ColoursSea, seaPlaces);

            for (int hexIndex = 0; hexIndex < Capacity; ++hexIndex)
            {
                var hex = HexData[hexIndex];
                if (hex.RegionId >= 0 && hex.RegionId < newIndex.Length)
                {
                    hex.RegionId = newIndex[hex.RegionId];
                }
            }

            isDirty = true;
            return true;
        }

        // Each region's place once the list is in ordinal order (a stable sort, so equal names keep
        // their order), or null if it already is.
        private static int[] SortedPlaces(List<string> list)
        {
            var byName = Enumerable.Range(0, list.Count).OrderBy(i => list[i], StringComparer.Ordinal).ToArray();
            var places = new int[list.Count];
            bool moved = false;

            for (int place = 0; place < byName.Length; ++place)
            {
                places[byName[place]] = place;
                moved |= byName[place] != place;
            }

            return moved ? places : null;
        }

        private static void Reorder(List<string> list, ColoursContainer colours, int[] places)
        {
            if (places == null)
            {
                return;
            }

            var names = new string[list.Count];
            for (int i = 0; i < places.Length; ++i)
            {
                names[places[i]] = list[i];
            }

            list.Clear();
            list.AddRange(names);

            // A colour array shorter than its list (no CA map has one) is left as it is: the colours
            // only tint regions in the editor.
            if (colours.Colours.Length >= places.Length)
            {
                var reordered = (int[])colours.Colours.Clone();
                for (int i = 0; i < places.Length; ++i)
                {
                    reordered[places[i]] = colours.Colours[i];
                }

                colours.SetColours(reordered);
            }
        }

        private void WriteCombinedStringArray(BinaryWriter bw, List<string> landArray, List<string> seaArray)
        {
            // Order is determined by RegionIndexRemapTable, which was rebuilt to preserve
            // the original on-disk order (with any new regions appended at the end).
            int totalCount    = landArray.Count + seaArray.Count;
            var combinedArray = new List<string>(totalCount);
            var typeArray     = new int[totalCount];

            for (int i = 0; i < totalCount; i++)
            {
                int appIdx     = RegionIndexRemapTable[i];
                string name    = GetRegionName(appIdx);
                combinedArray.Add(name);
                typeArray[i]   = (appIdx < landArray.Count) ? 1 : 2;
            }

            this.WriteIntArray(bw, typeArray);
            this.WriteStringArray(bw, combinedArray);
        }

        private void WriteHexData8(BinaryWriter bw, uint capacity, Hex[] hexData)
        {
            var hexDataBytes = new byte[capacity * 8];

            for (int hexIndex = 0; hexIndex < capacity; ++hexIndex)
            {
                var hex                         = hexData[hexIndex];

                var regionIndex                 = Bits.Pack(hex.RegionId + 1, REGION_INDEX_BITS, "Region index");
                var groundTypeIndex             = Bits.Pack(hex.GroundTypeIndex + 1, 7, "Ground type index");
                var attritionIndex              = Bits.Pack(hex.AttritionIndex + 1, ATTRITION_INDEX_BITS, "Attrition index");
                var climateIndex                = Bits.Pack(hex.ClimateIndex + 1, CLIMATE_INDEX_BITS, "Climate index");
                
                var cliffBeachSeaBits           = hex.IsSea ? 0b00000001 : hex.IsBeach ? 0b00000010 : hex.IsCliff ? 0b00000011 : 0;
                var regionIndexLowerBits        = (byte)(regionIndex << 3);
                var regionIndexUpperBits        = (byte)(regionIndex >> 5);
                var isNogoBit                   = (byte)((hex.IsImpassable ? 1 : 0) << 3);
                var townSlotIndexBit            = (byte)(Bits.Pack(hex.TownSlotIndex + 1, 4, "Town slot index") << 4);
                var roadEdgeMask                = (byte)((hex.RoadEdgeMask) << 1);
                var isBridgeBit                 = (byte)((hex.IsBridge ? 1 : 0) << 7);
                var isTownSprawlBit             = (byte)(hex.IsTownSprawl ? 1 : 0);
                var riverEdgeMask               = (byte)(hex.RiverEdgeMask);
                var tradeRouteMaskLower         = (byte)(hex.TradeRouteMask << 6);
                var tradeRouteMaskUpper         = (byte)(hex.TradeRouteMask >> 2);
                var groundTypeLowerBits         = (byte)(groundTypeIndex << 4);
                var groundTypeUpperBits         = (byte)((groundTypeIndex >> 4) & 0b00000111);
                var attritionBits               = (byte)(attritionIndex << 3);
                var climateBits                 = (byte)(climateIndex << 1);

                hexDataBytes[hexIndex * 8 + 0]  = (byte)(regionIndexLowerBits | cliffBeachSeaBits);
                hexDataBytes[hexIndex * 8 + 1]  = regionIndexUpperBits;
                hexDataBytes[hexIndex * 8 + 2]  = (byte)(townSlotIndexBit | isNogoBit);
                hexDataBytes[hexIndex * 8 + 3]  = (byte)(isBridgeBit | roadEdgeMask | isTownSprawlBit);
                hexDataBytes[hexIndex * 8 + 4]  = (byte)(tradeRouteMaskLower | riverEdgeMask);
                hexDataBytes[hexIndex * 8 + 5]  = (byte)(groundTypeLowerBits | tradeRouteMaskUpper);
                hexDataBytes[hexIndex * 8 + 6]  = (byte)(groundTypeUpperBits | attritionBits);
                hexDataBytes[hexIndex * 8 + 7]  = climateBits;
            }

            bw.Write(hexDataBytes);
        }

        private void WriteHexData16(BinaryWriter bw, uint capacity, Hex[] hexData)
        {
            var hexDataBytes = new byte[capacity * 16];
            var areaOfInterestShift = this.AreaOfInterestShift;
            var areaOfInterestBits  = this.AreaOfInterestIndexBits;

            for (int hexIndex = 0; hexIndex < capacity; ++hexIndex)
            {
                var hex                             = hexData[hexIndex];

                var regionIndex                     = Bits.Pack(hex.RegionId + 1, REGION_INDEX_BITS, "Region index");
                var groundTypeIndex                 = Bits.Pack(hex.GroundTypeIndex + 1, 7, "Ground type index");
                var attritionIndex                  = Bits.Pack(hex.AttritionIndex + 1, ATTRITION_INDEX_BITS, "Attrition index");
                var climateIndex                    = Bits.Pack(hex.ClimateIndex + 1, CLIMATE_INDEX_BITS, "Climate index");
                var areaOfInterestIndex             = Bits.Pack(hex.InterestIndex + 1, areaOfInterestBits, "Area of interest index");

                var cliffBeachSeaBits               = hex.IsSea ? 0b00000001 : hex.IsBeach ? 0b00000010 : hex.IsCliff ? 0b00000011 : 0;
                var regionIndexLowerBits            = (byte)(regionIndex << 3);
                var regionIndexUpperBits            = (byte)(regionIndex >> 5);
                var isNogoBit                       = (byte)((hex.IsImpassable ? 1 : 0) << 3);
                var townSlotIndexBit                = (byte)(Bits.Pack(hex.TownSlotIndex + 1, 4, "Town slot index") << 4);
                var roadEdgeMask                    = (byte)((hex.RoadEdgeMask) << 1);
                var isBridgeBit                     = (byte)((hex.IsBridge ? 1 : 0) << 7);
                var isTownSprawlBit                 = (byte)(hex.IsTownSprawl ? 1 : 0);
                var riverEdgeMask                   = (byte)(hex.RiverEdgeMask);
                var tradeRouteMaskLower             = (byte)(hex.TradeRouteMask << 6);
                var tradeRouteMaskUpper             = (byte)(hex.TradeRouteMask >> 2);
                var groundTypeLowerBits             = (byte)(groundTypeIndex << 4);
                var groundTypeUpperBits             = (byte)((groundTypeIndex >> 4) & 0b00000111);
                var attritionBits                   = (byte)(attritionIndex << 3);
                var climateBits                     = (byte)(climateIndex << 1);
                var areaOfInterestLowerBits         = (byte)(areaOfInterestIndex << areaOfInterestShift);
                var areaOfInterestUpperBits         = (byte)(areaOfInterestIndex >> (8 - areaOfInterestShift));
                var restrictionBits                 = (byte)(hex.RestrictionLvl);
                var regionHexEdgeMask               = (byte)(hex.RegionEdgeMask << 2);

                hexDataBytes[hexIndex * 16 + 0]     = (byte)(regionIndexLowerBits | cliffBeachSeaBits);
                hexDataBytes[hexIndex * 16 + 1]     = regionIndexUpperBits;
                hexDataBytes[hexIndex * 16 + 2]     = (byte)(townSlotIndexBit | isNogoBit);
                hexDataBytes[hexIndex * 16 + 3]     = (byte)(isBridgeBit | roadEdgeMask | isTownSprawlBit);
                hexDataBytes[hexIndex * 16 + 4]     = (byte)(tradeRouteMaskLower | riverEdgeMask);
                hexDataBytes[hexIndex * 16 + 5]     = (byte)(groundTypeLowerBits | tradeRouteMaskUpper);
                hexDataBytes[hexIndex * 16 + 6]     = (byte)(groundTypeUpperBits | attritionBits);
                hexDataBytes[hexIndex * 16 + 7]     = climateBits;
                hexDataBytes[hexIndex * 16 + 8]     = (byte)(areaOfInterestLowerBits | restrictionBits);
                hexDataBytes[hexIndex * 16 + 9]     = areaOfInterestUpperBits;
                hexDataBytes[hexIndex * 16 + 10]    = 0; // Reserved
                hexDataBytes[hexIndex * 16 + 11]    = 0; // Reserved
                hexDataBytes[hexIndex * 16 + 12]    = 0; // Reserved
                hexDataBytes[hexIndex * 16 + 13]    = 0; // Reserved
                hexDataBytes[hexIndex * 16 + 14]    = 0; // Reserved
                hexDataBytes[hexIndex * 16 + 15]    = regionHexEdgeMask;
            }

            bw.Write(hexDataBytes);
        }

        private void WriteHexData(BinaryWriter bw, int minorVersion, uint width, uint height, Hex[] hexData)
        {
            Capacity = width * height;

            bw.Write(width);
            bw.Write(height);

            if (minorVersion == 0x0D)
            {
                this.WriteHexData8(bw, Capacity, hexData);
            }
            else
            {
                this.WriteHexData16(bw, Capacity, hexData);
            }
        }

        private void WriteIntArray(BinaryWriter bw, int[] array)
        {
            bw.Write(array.Length);
            for (int i = 0; i < array.Length; ++i)
            {
                bw.Write(array[i]);
            }
        }

        #endregion

        #region Read helpers

        private void ReadHeader(BinaryReader br)
        {
            MajorFileVersion        = br.ReadInt32();
            MinorFileVersion        = br.ReadInt32();

            if (MinorFileVersion >= 0x12)
            {
                Timestamp           = br.ReadUInt64();
            }

            GameName                = this.ReadAsciiString(br);
            CampaignMapName         = this.ReadAsciiString(br);

            // "phar" covers both Pharaoh and Pharaoh Dynasties. Only Dynasties uses the combined
            // region layout, and it is the one written as 0x14; vanilla Pharaoh is a plain 0x12 map.
            if (GameName == "phar" && MinorFileVersion == DYNASTIES_MINOR_VER)
            {
                MinorFileVersion = FAKE_DYNASTIES_MINOR_VER;
            }
        }

        private string ReadAsciiString(BinaryReader br)
        {
            var length = br.ReadInt32();
            return Encoding.ASCII.GetString(br.ReadBytes(length));
        }

        private void ReadHexData8(BinaryReader br, uint capacity)
        {
            byte byteValueOffset1;
            byte byteValueOffset2;
            byte byteValueOffset3;
            byte byteValueOffset4;
            byte byteValueOffset5;
            byte byteValueOffset6;
            byte byteValueOffset7;
            byte byteValueOffset8;

            for (int hexIndex = 0; hexIndex < capacity; ++hexIndex)
            {
                HexGridUtility.CoordsFromIndex(hexIndex, (int)MapWidth, out int row, out int col);

                HexData[hexIndex]   = new Hex(col, row, hexIndex);
                var hex             = HexData[hexIndex];

                byteValueOffset1    = br.ReadByte();
                byteValueOffset2    = br.ReadByte();
                byteValueOffset3    = br.ReadByte();
                byteValueOffset4    = br.ReadByte();
                byteValueOffset5    = br.ReadByte();
                byteValueOffset6    = br.ReadByte();
                byteValueOffset7    = br.ReadByte();
                byteValueOffset8    = br.ReadByte();

                hex.IsSea           = (byteValueOffset1 & 0b00000011) == 0b00000001;
                hex.IsBeach         = (byteValueOffset1 & 0b00000011) == 0b00000010;
                hex.IsCliff         = (byteValueOffset1 & 0b00000011) == 0b00000011;
                hex.RegionId        = ((byteValueOffset2 << 5) | (byteValueOffset1 >> 3)) - 1;
                hex.IsPassable      = (byteValueOffset3 & 0b00001000) != 0b00001000;
                hex.TownSlotIndex   = (sbyte)((byteValueOffset3 >> 4) - 1);
                hex.IsTownSprawl    = (byteValueOffset4 & 0b00000001) == 0b00000001;
                hex.IsBridge        = (byteValueOffset4 & 0b10000000) == 0b10000000;
                hex.RoadEdgeMask    = (byte)((byteValueOffset4 & 0b01111110) >> 1);
                hex.IsRoad          = hex.RoadEdgeMask > 0;
                hex.RiverEdgeMask   = (byte)(byteValueOffset5 & 0b00111111);
                hex.IsRiver         = hex.RiverEdgeMask > 0;
                hex.TradeRouteMask  = (byte)(((byteValueOffset6 & 0b00001111) << 2) | ((byteValueOffset5 & 0b11000000) >> 6));
                hex.IsTradeRoute    = hex.TradeRouteMask > 0;
                hex.GroundTypeIndex = (sbyte)((((byteValueOffset7 & 0b00000111) << 4) | (byteValueOffset6 >> 4)) - 1);
                hex.AttritionIndex  = (sbyte)((byteValueOffset7 >> 3) - 1);
                hex.ClimateIndex    = (sbyte)((byteValueOffset8 >> 1) - 1);
            }
        }

        // The Area of Interest index + 1 ends at bit 8 of bytes 8-9 (bit 0 of byte 9), the last bit
        // the Assembly Kit's map_data builder copies. Warhammer 3 (0x14) starts it at bit 4, which
        // leaves 5 bits; bit 3 is not part of it, and what it means is unknown. Three Kingdoms (0x13)
        // starts it at bit 3, which leaves 6 bits. The other versions have no Area of Interest.
        public int AreaOfInterestShift => MinorFileVersion == 0x13 ? 3 : 4;

        public int AreaOfInterestIndexBits => 9 - AreaOfInterestShift;

        private void ReadHexData16(BinaryReader br, uint capacity)
        {
            byte byteValueOffset1;
            byte byteValueOffset2;
            byte byteValueOffset3;
            byte byteValueOffset4;
            byte byteValueOffset5;
            byte byteValueOffset6;
            byte byteValueOffset7;
            byte byteValueOffset8;
            byte byteValueOffset9;
            byte byteValueOffset10;
            byte byteValueOffset16;

            // Only Pharaoh Dynasties' combined region list has a remap table; vanilla Pharaoh
            // maps (0x12) are also "phar" but list land and sea regions apart.
            bool remapPharaohRegions = MinorFileVersion == FAKE_DYNASTIES_MINOR_VER;
            var areaOfInterestShift  = this.AreaOfInterestShift;
            var areaOfInterestMask   = (1 << this.AreaOfInterestIndexBits) - 1;

            for (int hexIndex = 0; hexIndex < capacity; ++hexIndex)
            {
                HexGridUtility.CoordsFromIndex(hexIndex, (int)MapWidth, out int row, out int col);

                HexData[hexIndex]   = new Hex(col, row, hexIndex);
                var hex             = HexData[hexIndex];

                byteValueOffset1    = br.ReadByte();
                byteValueOffset2    = br.ReadByte();
                byteValueOffset3    = br.ReadByte();
                byteValueOffset4    = br.ReadByte();
                byteValueOffset5    = br.ReadByte();
                byteValueOffset6    = br.ReadByte();
                byteValueOffset7    = br.ReadByte();
                byteValueOffset8    = br.ReadByte();
                byteValueOffset9    = br.ReadByte();
                byteValueOffset10   = br.ReadByte();
                br.ReadByte();      // Reserved
                br.ReadByte();      // Reserved
                br.ReadByte();      // Reserved
                br.ReadByte();      // Reserved
                br.ReadByte();      // Reserved
                byteValueOffset16   = br.ReadByte();

                hex.IsSea           = (byteValueOffset1 & 0b00000011) == 0b00000001;
                hex.IsBeach         = (byteValueOffset1 & 0b00000011) == 0b00000010;
                hex.IsCliff         = (byteValueOffset1 & 0b00000011) == 0b00000011;
                hex.RegionId        = ((byteValueOffset2 << 5) | (byteValueOffset1 >> 3)) - 1;
                hex.IsPassable      = (byteValueOffset3 & 0b00001000) != 0b00001000;
                hex.TownSlotIndex   = (sbyte)((byteValueOffset3 >> 4) - 1);
                hex.IsTownSprawl    = (byteValueOffset4 & 0b00000001) == 0b00000001;
                hex.IsBridge        = (byteValueOffset4 & 0b10000000) == 0b10000000;
                hex.RoadEdgeMask    = (byte)((byteValueOffset4 & 0b01111110) >> 1);
                hex.IsRoad          = hex.RoadEdgeMask > 0;
                hex.RiverEdgeMask   = (byte)(byteValueOffset5 & 0b00111111);
                hex.IsRiver         = hex.RiverEdgeMask > 0;
                hex.TradeRouteMask  = (byte)(((byteValueOffset6 & 0b00001111) << 2) | ((byteValueOffset5 & 0b11000000) >> 6));
                hex.IsTradeRoute    = hex.TradeRouteMask > 0;
                hex.GroundTypeIndex = (sbyte)((((byteValueOffset7 & 0b00000111) << 4) | (byteValueOffset6 >> 4)) - 1);
                hex.AttritionIndex  = (sbyte)((byteValueOffset7 >> 3) - 1);
                hex.ClimateIndex    = (sbyte)((byteValueOffset8 >> 1) - 1);
                hex.InterestIndex   = (sbyte)(((((byteValueOffset10 << 8) | byteValueOffset9) >> areaOfInterestShift) & areaOfInterestMask) - 1);
                hex.RestrictionLvl  = (byte)(byteValueOffset9 & 0b00000111);
                hex.RegionEdgeMask  = (byte)(byteValueOffset16 >> 2);
                hex.IsBorder        = hex.RegionEdgeMask > 0;

                if (remapPharaohRegions && hex.RegionId >= 0)
                {
                    // A .hex referencing a region beyond the combined list must not abort the load.
                    hex.RegionId = RegionIndexRemapTable.TryGetValue(hex.RegionId, out int remappedIndex)
                                 ? remappedIndex
                                 : Hex.INVALID_REGION_INDEX;
                }
            }
        }

        private void ReadHexData(BinaryReader br, int minorVersion)
        {
            MapWidth    = br.ReadUInt32();
            MapHeight   = br.ReadUInt32();

            Capacity    = MapWidth * MapHeight;
            HexData     = new Hex[Capacity];

            if (minorVersion == 0x0D)
            {
                this.ReadHexData8(br, Capacity);
            }
            else
            {
                this.ReadHexData16(br, Capacity);
            }
        }

        // The masks' names come before the colour tables, their bitmaps after the hex data, each
        // list with its own count.
        private void ReadCampaignMaskNames(BinaryReader br)
        {
            int count       = br.ReadInt32();
            CampaignMasks   = new List<CampaignMask>(count);

            for (int i = 0; i < count; ++i)
            {
                var name    = this.ReadAsciiString(br);
                var value   = br.ReadUInt32();
                CampaignMasks.Add(new CampaignMask(name, value));
            }
        }

        private void ReadCampaignMaskBitmaps(BinaryReader br)
        {
            int count = br.ReadInt32();
            if (count != CampaignMasks.Count)
            {
                LoggerViewModel.Log($"map.hex lists {CampaignMasks.Count} campaign masks but {count} mask bitmaps; " +
                                    "a mask without one keeps no hexes masked.", LogLevel.Warning);
            }

            for (int i = 0; i < count; ++i)
            {
                var bitmap = br.ReadBytes(br.ReadInt32());
                if (i < CampaignMasks.Count)
                {
                    CampaignMasks[i] = new CampaignMask(CampaignMasks[i].Name, CampaignMasks[i].Value, bitmap);
                }
            }
        }

        public void SetCampaignMasks(IEnumerable<CampaignMask> masks)
        {
            CampaignMasks = masks.ToList();
        }

        private void WriteCampaignMaskNames(BinaryWriter bw)
        {
            bw.Write(CampaignMasks.Count);

            foreach (var mask in CampaignMasks)
            {
                this.WriteAsciiString(bw, mask.Name);
                bw.Write(mask.Value);
            }
        }

        private void WriteCampaignMaskBitmaps(BinaryWriter bw, uint width, uint height)
        {
            int size = CampaignMask.BitmapSize(width, height);

            bw.Write(CampaignMasks.Count);

            foreach (var mask in CampaignMasks)
            {
                bw.Write(size);
                bw.Write(mask.Bitmap.Length == size ? mask.Bitmap : new byte[size]);
            }
        }

        private int[] ReadIntArray(BinaryReader br)
        {
            int arraySize = br.ReadInt32();
            var arrayData = new int[arraySize];

            for (int i = 0; i < arraySize; ++i)
            {
                arrayData[i] = br.ReadInt32();
            }

            return arrayData;
        }

        private string[] ReadStringArray(BinaryReader br)
        {
            int stringLen;
            int arraySize = br.ReadInt32();

            var array = new string[arraySize];
            for (int i = 0; i < arraySize; ++i)
            {
                stringLen = br.ReadInt32();
                array[i] = Encoding.ASCII.GetString(br.ReadBytes(stringLen));
            }

            return array;
        }

        private List<string> GetRegionsFromCombinedList(HexType type, int[] regionTypes, string[] combinedRegions)
        {
            var regions = new List<string>();

            for (int i = 0; i < regionTypes.Length; ++i)
            {
                if (regionTypes[i] == (int)type + 1)
                {
                    regions.Add(combinedRegions[i]);
                }
            }

            return regions;
        }

        #endregion

        public void SetDirty()
        {
            isDirty = true;
        }

        public void NotifyLayerChanged(LayerType layer)
        {
            OnLayerChanged?.Invoke(this, new LayerChangedEventArgs(layer));
        }

        public int GetColour(bool isSea, int colourIndex)
        {
            if (isSea)
            {
                if (colourIndex < 0 || colourIndex >= ColoursSea.Colours.Length)
                {
                    return ColourTable.Zero;
                }

                return ColoursSea.Colours[colourIndex];
            }
            else
            {
                if (colourIndex < 0 || colourIndex >= ColoursLand.Colours.Length)
                {
                    return ColourTable.Zero;
                }

                return ColoursLand.Colours[colourIndex];
            }
        }

        public bool IsSeaGroundType(sbyte groundTypeIndex)
        {
            if (groundTypeIndex == Hex.INVALID_GROUND_TYPE_INDEX)
            {
                return false;
            }

            return groundTypeIndex >= LandGroundTypes.Count;
        }

        /// <summary>
        /// A hex is eligible to be painted as a beach if it's land - by either its ground type or
        /// its region type, since the two aren't enforced to match - and has at least one sea
        /// neighbour, again by either definition.
        /// </summary>
        public bool IsEligibleForBeach(Hex hex)
        {
            var isLand = hex.IsLand || IsSeaGroundType(hex.GroundTypeIndex) == false;
            if (isLand == false)
            {
                return false;
            }

            for (ushort dir = 0; dir < HexGridUtility.NEIGHBOURS_COUNT; ++dir)
            {
                var nbrIndex = GetNeighbourIndex(hex, dir);
                if (nbrIndex == -1)
                {
                    continue;
                }

                var nbr = HexData[nbrIndex];
                if (nbr.IsSea || IsSeaGroundType(nbr.GroundTypeIndex))
                {
                    return true;
                }
            }

            return false;
        }

        public void RenameMap(string newName)
        {
            CampaignMapName = newName;
            SetDirty();
        }
    }
}
