using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Data;
using System.Windows.Input;

namespace CAIME.ViewModels
{
    /// <summary>
    /// A row of the database list: one database entry, and whether the map will have a swatch for it
    /// after OK. The database list never changes; only this flag does.
    /// </summary>
    public sealed class DatabaseEntryItem : BaseViewModel
    {
        public string Key   { get; }
        public bool   IsSea { get; }

        private bool isInMap;
        public bool IsInMap
        {
            get => isInMap;
            set
            {
                isInMap = value;
                OnPropertyChanged(nameof(IsInMap));
            }
        }

        public DatabaseEntryItem(string key, bool isSea, bool isInMap)
        {
            Key          = key;
            IsSea        = isSea;
            this.isInMap = isInMap;
        }
    }

    /// <summary>A row of the map list: one of the swatches the map has now.</summary>
    public sealed class MapSwatchItem : BaseViewModel
    {
        public string Key          { get; }
        public bool   IsSea        { get; }
        public int    HexCount     { get; }
        public bool   IsInDatabase { get; }

        /// <summary>What the row says next to the key.</summary>
        public string Note
        {
            get
            {
                var note = HexCount == 1 ? "1 hex" : $"{HexCount} hexes";
                return IsInDatabase ? note : note + ", not in the database";
            }
        }

        private bool isPendingRemoval;
        /// <summary>Whether OK will remove the swatch.</summary>
        public bool IsPendingRemoval
        {
            get => isPendingRemoval;
            set
            {
                isPendingRemoval = value;
                OnPropertyChanged(nameof(IsPendingRemoval));
            }
        }

        public MapSwatchItem(string key, bool isSea, int hexCount, bool isInDatabase)
        {
            Key          = key;
            IsSea        = isSea;
            HexCount     = hexCount;
            IsInDatabase = isInDatabase;
        }
    }

    /// <summary>A row of the changes list: a swatch OK will add to the map, or remove from it.</summary>
    public sealed class SwatchChangeItem
    {
        public string Key        { get; }
        public bool   IsSea      { get; }
        public bool   IsAddition { get; }

        /// <summary>For a removal, how many hexes are painted with the swatch; 0 for an addition.</summary>
        public int HexCount { get; }

        public string Sign => IsAddition ? "+" : "−";

        /// <summary>What the row says next to the key: only removals of painted swatches say anything.</summary>
        public string Note => IsAddition || HexCount == 0 ? string.Empty : (HexCount == 1 ? "1 hex left with none" : $"{HexCount} hexes left with none");

        public SwatchChangeItem(string key, bool isSea, bool isAddition, int hexCount)
        {
            Key        = key;
            IsSea      = isSea;
            IsAddition = isAddition;
            HexCount   = hexCount;
        }
    }

    /// <summary>
    /// One tab of the Database Swatches window: a layer's database entries, the changes OK will
    /// make, and the map's swatches as they are now. Changes only reach the map in <see cref="Apply"/>.
    /// </summary>
    public sealed class DatabaseSwatchesLayerViewModel : BaseViewModel
    {
        private readonly Dictionary<string, MapSwatchItem>     _mapSwatchesByKey;
        private readonly Dictionary<string, DatabaseEntryItem> _databaseEntriesByKey;

        public LayerType Layer  { get; }
        public string    Header { get; }

        /// <summary>Every database entry for the layer, land before sea, by key.</summary>
        public ObservableCollection<DatabaseEntryItem> DatabaseEntries { get; }

        /// <summary><see cref="DatabaseEntries"/> as the list shows it, narrowed by <see cref="Filter"/>.</summary>
        public ICollectionView DatabaseEntriesView { get; }

        /// <summary>The changes OK will make, additions before removals.</summary>
        public ObservableCollection<SwatchChangeItem> Changes { get; } = new ObservableCollection<SwatchChangeItem>();

        /// <summary>The map's swatches as they are now, land before sea, by key. Never changes.</summary>
        public IReadOnlyList<MapSwatchItem> MapSwatches { get; }

        public ICommand AddCommand     { get; }
        public ICommand AddAllCommand  { get; }
        public ICommand RemoveCommand  { get; }
        public ICommand DiscardCommand { get; }

        private string filter = string.Empty;
        public string Filter
        {
            get => filter;
            set
            {
                filter = value ?? string.Empty;
                OnPropertyChanged(nameof(Filter));
                DatabaseEntriesView.Refresh();
            }
        }

        /// <summary>A line under the lists about how the map will compare with the database after OK.</summary>
        public string Summary
        {
            get
            {
                var missing = DatabaseEntries.Count(e => e.IsInMap == false);
                var extra   = MapSwatches.Count(s => s.IsInDatabase == false && s.IsPendingRemoval == false);

                if (Layer == LayerType.Regions)
                {
                    if (missing == 0 && extra == 0)
                    {
                        return "After OK, the map's regions will match its campaign_map_regions rows.";
                    }

                    return $"Regions must match this map's campaign_map_regions rows. After OK, {missing} will not be " +
                           $"in the map and {extra} not in the database; the Regions validator reports each as an error.";
                }

                var count = MapSwatches.Count(s => s.IsPendingRemoval == false) + Changes.Count(c => c.IsAddition);
                return $"The map needs only the entries it paints with. After OK: {count} in the map, " +
                       $"{missing} more in the database." +
                       (extra > 0 ? $" {extra} in the map are not in the database." : string.Empty);
            }
        }

        public DatabaseSwatchesLayerViewModel(LayerType layer, IEnumerable<DatabaseSwatchEntry> databaseEntries,
                                              IEnumerable<DatabaseSwatchEntry> mapEntries, IReadOnlyDictionary<string, int> hexCounts)
        {
            Layer  = layer;
            Header = HeaderFor(layer);

            var databaseKeys = new HashSet<string>();
            var mapKeys      = new HashSet<string>(mapEntries.Select(e => e.Key));

            DatabaseEntries = new ObservableCollection<DatabaseEntryItem>(
                databaseEntries.Where(e => databaseKeys.Add(e.Key))
                               .OrderBy(e => e.IsSea).ThenBy(e => e.Key, StringComparer.Ordinal)
                               .Select(e => new DatabaseEntryItem(e.Key, e.IsSea, mapKeys.Contains(e.Key))));
            _databaseEntriesByKey = DatabaseEntries.ToDictionary(e => e.Key);

            MapSwatches = mapEntries.OrderBy(e => e.IsSea).ThenBy(e => e.Key, StringComparer.Ordinal)
                                    .Select(e => new MapSwatchItem(e.Key, e.IsSea, hexCounts.TryGetValue(e.Key, out var count) ? count : 0,
                                                                   isInDatabase: databaseKeys.Contains(e.Key)))
                                    .ToList();
            _mapSwatchesByKey = MapSwatches.ToDictionary(s => s.Key);

            DatabaseEntriesView = CollectionViewSource.GetDefaultView(DatabaseEntries);
            DatabaseEntriesView.Filter = o => filter.Length == 0 ||
                                              ((DatabaseEntryItem)o).Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;

            AddCommand     = new RelayCommand<IList>(items => Add(Cast<DatabaseEntryItem>(items)));
            AddAllCommand  = new RelayCommand<object>(_ => Add(DatabaseEntriesView.Cast<DatabaseEntryItem>()));
            RemoveCommand  = new RelayCommand<IList>(items => Remove(Cast<MapSwatchItem>(items)));
            DiscardCommand = new RelayCommand<IList>(items => Discard(Cast<SwatchChangeItem>(items)));
        }

        /// <summary>
        /// Stages swatches for these database entries. One the map has already is skipped, unless its
        /// removal is pending: that removal is dropped instead.
        /// </summary>
        public void Add(IEnumerable<DatabaseEntryItem> entries)
        {
            foreach (var entry in entries.Where(e => e.IsInMap == false).ToList())
            {
                if (_mapSwatchesByKey.ContainsKey(entry.Key))
                {
                    Discard(Changes.Where(c => c.Key == entry.Key));
                    continue;
                }

                Insert(new SwatchChangeItem(entry.Key, entry.IsSea, isAddition: true, hexCount: 0));
                entry.IsInMap = true;
            }

            OnPropertyChanged(nameof(Summary));
        }

        /// <summary>Stages these map swatches for removal.</summary>
        public void Remove(IEnumerable<MapSwatchItem> swatches)
        {
            foreach (var swatch in swatches.Where(s => s.IsPendingRemoval == false).ToList())
            {
                Insert(new SwatchChangeItem(swatch.Key, swatch.IsSea, isAddition: false, hexCount: swatch.HexCount));
                swatch.IsPendingRemoval = true;

                if (_databaseEntriesByKey.TryGetValue(swatch.Key, out var entry))
                {
                    entry.IsInMap = false;
                }
            }

            OnPropertyChanged(nameof(Summary));
        }

        /// <summary>Drops these changes, leaving the map's swatch as it is.</summary>
        public void Discard(IEnumerable<SwatchChangeItem> changes)
        {
            foreach (var change in changes.ToList())
            {
                if (Changes.Remove(change) == false)
                {
                    continue;
                }

                if (change.IsAddition == false && _mapSwatchesByKey.TryGetValue(change.Key, out var swatch))
                {
                    swatch.IsPendingRemoval = false;
                }

                if (_databaseEntriesByKey.TryGetValue(change.Key, out var entry))
                {
                    entry.IsInMap = change.IsAddition == false;
                }
            }

            OnPropertyChanged(nameof(Summary));
        }

        /// <summary>The swatches OK will add.</summary>
        public IEnumerable<SwatchChangeItem> PendingAdds => Changes.Where(c => c.IsAddition);

        /// <summary>The map's swatches OK will remove.</summary>
        public IEnumerable<SwatchChangeItem> PendingRemovals => Changes.Where(c => c.IsAddition == false);

        public bool HasChanges => Changes.Count > 0;

        /// <summary>
        /// Makes the staged changes to the map: removals first, then additions. Returns the keys that
        /// could not be added or removed.
        /// </summary>
        public List<string> Apply(MapHexEditor editor)
        {
            var failed = new List<string>();

            foreach (var change in PendingRemovals.ToList())
            {
                if (DatabaseSwatches.Remove(editor, Layer, change.Key) == false)
                {
                    failed.Add(change.Key);
                }
            }

            foreach (var change in PendingAdds.ToList())
            {
                if (DatabaseSwatches.Add(editor, Layer, change.Key, change.IsSea) == false)
                {
                    failed.Add(change.Key);
                }
            }

            return failed;
        }

        // Additions before removals; within each, land before sea, by key.
        private void Insert(SwatchChangeItem change)
        {
            var place = 0;
            while (place < Changes.Count && Compare(Changes[place], change) < 0)
            {
                ++place;
            }

            Changes.Insert(place, change);
        }

        private static int Compare(SwatchChangeItem a, SwatchChangeItem b)
        {
            if (a.IsAddition != b.IsAddition)
            {
                return a.IsAddition ? -1 : 1;
            }

            return a.IsSea != b.IsSea ? a.IsSea.CompareTo(b.IsSea) : string.CompareOrdinal(a.Key, b.Key);
        }

        private static IEnumerable<T> Cast<T>(IList items)
        {
            return items == null ? Enumerable.Empty<T>() : items.Cast<T>();
        }

        private static string HeaderFor(LayerType layer)
        {
            switch (layer)
            {
                case LayerType.Regions:         return "Regions";
                case LayerType.GroundTypes:     return "Ground types";
                case LayerType.Climates:        return "Climates";
                case LayerType.Attritions:      return "Attritions";
                case LayerType.AreasOfInterest: return "Areas of interest";
            }

            return layer.ToString();
        }
    }

    /// <summary>
    /// The Database Swatches window: one tab per layer whose swatches are named after database rows.
    /// Brings swatches from the database into the map and removes the map's own; it never writes
    /// the database.
    /// </summary>
    public sealed class DatabaseSwatchesViewModel : BaseViewModel
    {
        private readonly MapHexEditor _editor;

        public List<DatabaseSwatchesLayerViewModel> Tabs { get; }

        public DatabaseSwatchesViewModel(Project project, IEnumerable<LayerType> mapLayers)
            : this(project.Database, project.MapHexFile, project.MapHexEditor, mapLayers)
        {
        }

        public DatabaseSwatchesViewModel(DatabaseViewModel database, MapHexFile map, MapHexEditor editor, IEnumerable<LayerType> mapLayers)
        {
            _editor = editor;

            var layers = new HashSet<LayerType>(mapLayers);
            Tabs = DatabaseSwatches.Layers
                .Where(layers.Contains)
                .Select(layer => new DatabaseSwatchesLayerViewModel(
                    layer,
                    DatabaseSwatches.Entries(database, layer),
                    DatabaseSwatches.MapEntries(map, layer),
                    DatabaseSwatches.HexCounts(map, layer)))
                .ToList();
        }

        public bool HasChanges => Tabs.Any(t => t.HasChanges);

        /// <summary>The removals OK will make of swatches that hexes are painted with.</summary>
        public List<SwatchChangeItem> PaintedRemovals => Tabs.SelectMany(t => t.PendingRemovals).Where(c => c.HexCount > 0).ToList();

        /// <summary>Makes every tab's staged changes to the map and logs what was done.</summary>
        public void Apply()
        {
            var added   = Tabs.Sum(t => t.PendingAdds.Count());
            var removed = Tabs.Sum(t => t.PendingRemovals.Count());
            var failed  = Tabs.SelectMany(t => t.Apply(_editor)).ToList();

            foreach (var key in failed)
            {
                LoggerViewModel.Log($"Database Swatches: could not change '{key}'. See the messages above for details.", LogLevel.Error);
            }

            LoggerViewModel.Log($"Database Swatches: {added} swatch(es) to add, {removed} to remove" +
                                (failed.Count > 0 ? $", {failed.Count} failed." : ", all done."), LogLevel.Info);
        }
    }
}
