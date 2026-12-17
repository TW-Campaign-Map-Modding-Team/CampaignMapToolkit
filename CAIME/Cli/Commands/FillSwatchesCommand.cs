using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CAIME
{
    internal sealed class FillSwatchesCommand : MapCommand
    {
        private const string LayerOption  = "--layer";
        private const string AllOption    = "--all";
        private const string KeyOption    = "--key";
        private const string DryRunOption = "--dry-run";
        private const string SeaOption    = "--sea";

        private static readonly LayerType[] FillableLayers =
        {
            LayerType.Regions,
            LayerType.GroundTypes,
            LayerType.Climates,
            LayerType.Attritions,
            LayerType.AreasOfInterest,
        };

        private sealed class DatabaseEntry
        {
            public LayerType Layer;
            public string    Key;
            public bool      IsSea;
        }

        public override string Name    => "fill-swatches";
        public override string Summary => "Add swatches to the map from the database, by key.";
        public override bool ModifiesMap => true;

        public override string[] Usage => new[]
        {
            "--map <path> --layer <layer> [--layer <layer> ...] --key <key> [--key <key> ...] [--dry-run]",
            "--map <path> --layer regions --key <key> [--key <key> ...] --sea [--dry-run]",
            "--map <path> --all [--layer <layer> ...] [--dry-run]",
        };

        protected override void DeclareOptions(CliOptions options)
        {
            options.List(LayerOption, "-l").Flag(AllOption).List(KeyOption, "-k").Flag(DryRunOption).Flag(SeaOption);
        }

        protected override bool ValidateArguments(CliArguments args)
        {
            var hasAll  = args.Has(AllOption);
            var hasKeys = args.Has(KeyOption);

            if (hasAll && hasKeys)
            {
                CliConsole.Error($"Pass either '{KeyOption} <key>' or '{AllOption}', not both.");
                return false;
            }

            if (hasAll == false && hasKeys == false)
            {
                CliConsole.Error($"Name the swatches to add with '{KeyOption} <key>', or pass '{AllOption}' " +
                                 "to add every database entry the map does not have yet.");
                return false;
            }

            if (hasKeys && args.Has(LayerOption) == false)
            {
                CliConsole.Error($"'{KeyOption}' needs the layer the keys belong to: '{LayerOption} <layer>'.");
                return false;
            }

            if (args.Has(SeaOption) && hasKeys == false)
            {
                CliConsole.Error($"'{SeaOption}' marks the '{KeyOption}' regions as sea; name them with '{KeyOption} <key>'.");
                return false;
            }

            return true;
        }

        public override int Execute(CliSession session, CliArguments args)
        {
            if (TryGetLayers(session, args, out var layers) == false)
            {
                return CliConsole.ExitUsageError;
            }

            var isSea = args.Has(SeaOption);
            if (isSea && (layers.Count != 1 || layers[0] != LayerType.Regions))
            {
                CliConsole.Error($"'{SeaOption}' is only for '{LayerOption} regions': the database says which ground types are sea.");
                return CliConsole.ExitUsageError;
            }

            var database = session.Project.Database;
            if (session.Project.IsDatabaseLoaded == false)
            {
                CliConsole.Error($"The {session.Project.Game} database isn't loaded, so there is nothing to fill from. " +
                                 "Check the RPFM path: config get rpfm-path");
                return CliConsole.ExitProcessingError;
            }

            var entries = layers.SelectMany(layer => DatabaseEntries(database, layer)).ToList();

            var keys = args.Values(KeyOption);
            if (keys.Count > 0)
            {
                var unknown = keys.FirstOrDefault(key => entries.Any(e => e.Key == key) == false);
                if (unknown != null)
                {
                    CliConsole.Error($"'{unknown}' is not in the database for the {CliNames.LayerList(layers)} layer(s) of this map.");
                    return CliConsole.ExitUsageError;
                }

                entries = entries.Where(e => keys.Contains(e.Key)).ToList();
            }

            // No pack's table says whether a region is sea: CAIME knows only for the map's own regions.
            // A new region is added as land unless --sea says otherwise.
            if (isSea)
            {
                entries.ForEach(e => e.IsSea = true);
            }

            var missing = entries.Where(e => ExistingKeys(session.Map, e.Layer).Contains(e.Key) == false).ToList();
            if (missing.Count == 0)
            {
                CliConsole.Info("The map already has a swatch for every database entry asked for.");
                return CliConsole.ExitSuccess;
            }

            var dryRun = args.Has(DryRunOption);
            foreach (var entry in missing)
            {
                var description = $"{CliNames.Layer(entry.Layer)}: {entry.Key}{(entry.IsSea ? " (sea)" : string.Empty)}";

                if (dryRun)
                {
                    CliConsole.Info($"  would create {description}");
                    continue;
                }

                if (Create(session.Project.MapHexEditor, entry) == false)
                {
                    CliConsole.Error($"Could not create {description}. See the messages above for details.");
                    return CliConsole.ExitProcessingError;
                }

                CliConsole.Info($"  created {description}");
            }

            session.RefreshSwatches();

            var verb = dryRun ? "Would create" : "Created";
            CliConsole.Info($"{verb} {missing.Count} swatch(es).");
            return CliConsole.ExitSuccess;
        }

        private static bool TryGetLayers(CliSession session, CliArguments args, out List<LayerType> layers)
        {
            layers = new List<LayerType>();

            if (args.Has(LayerOption) == false)
            {
                // Only reachable with --all: every layer of this map that can be filled.
                layers.AddRange(FillableLayers.Where(session.Layers.Contains));
                return true;
            }

            foreach (var name in args.Values(LayerOption))
            {
                if (session.TryGetLayer(name, out var layer) == false)
                {
                    return false;
                }

                if (FillableLayers.Contains(layer) == false)
                {
                    CliConsole.Error($"The {CliNames.Layer(layer)} layer's swatches are fixed, not read from the database. " +
                                     $"Layers that can be filled: {CliNames.LayerList(FillableLayers.Where(session.Layers.Contains))}.");
                    return false;
                }

                if (layers.Contains(layer) == false)
                {
                    layers.Add(layer);
                }
            }

            return true;
        }

        private static IEnumerable<DatabaseEntry> DatabaseEntries(DatabaseViewModel database, LayerType layer)
        {
            switch (layer)
            {
                case LayerType.Regions:
                    return database.CachedRegions.Select(r => new DatabaseEntry { Layer = layer, Key = r.Key, IsSea = r.IsSea });
                case LayerType.GroundTypes:
                    return database.CachedGroundTypes.Select(g => new DatabaseEntry { Layer = layer, Key = g.Key, IsSea = g.IsSea });
                case LayerType.Climates:
                    return database.CachedClimates.Select(c => new DatabaseEntry { Layer = layer, Key = c.Key });
                case LayerType.Attritions:
                    return database.CachedAttritions.Select(a => new DatabaseEntry { Layer = layer, Key = a.Key });
                case LayerType.AreasOfInterest:
                    return database.CachedAreasOfInterest.Select(a => new DatabaseEntry { Layer = layer, Key = a.Key });
            }

            return Enumerable.Empty<DatabaseEntry>();
        }

        private static HashSet<string> ExistingKeys(MapHexFile map, LayerType layer)
        {
            switch (layer)
            {
                case LayerType.Regions:         return new HashSet<string>(map.LandRegions.Concat(map.SeaRegions));
                case LayerType.GroundTypes:     return new HashSet<string>(map.LandGroundTypes.Concat(map.SeaGroundTypes));
                case LayerType.Climates:        return new HashSet<string>(map.Climates);
                case LayerType.Attritions:      return new HashSet<string>(map.Attritions);
                case LayerType.AreasOfInterest: return new HashSet<string>(map.AreasOfInterest);
            }

            return new HashSet<string>();
        }

        private static bool Create(MapHexEditor editor, DatabaseEntry entry)
        {
            switch (entry.Layer)
            {
                case LayerType.Regions:         return editor.CreateNewRegion(entry.Key, entry.IsSea)      != Hex.INVALID_REGION_INDEX;
                case LayerType.GroundTypes:     return editor.CreateNewGroundType(entry.Key, entry.IsSea)  != Hex.INVALID_GROUND_TYPE_INDEX;
                case LayerType.Climates:        return editor.CreateNewClimate(entry.Key)                  != Hex.INVALID_CLIMATE_INDEX;
                case LayerType.Attritions:      return editor.CreateNewAttrition(entry.Key)                != Hex.INVALID_ATTRITION_INDEX;
                case LayerType.AreasOfInterest: return editor.CreateNewAreaOfInterest(entry.Key)           != Hex.INVALID_AREA_OF_INT_INDEX;
            }

            return false;
        }

        protected override void DescribeOptions(StringBuilder help)
        {
            DescribeMapOptions(help, ModifiesMap);
            Option(help, "--layer, -l <layer>", "Layer the swatches are for. Repeatable. One of:\n" + CliNames.LayerList(FillableLayers) + ".\nRequired with --key.");
            Option(help, "--key, -k <key>", "Database key of a swatch to add. Repeatable.");
            Option(help, "--all", "Instead of --key: add every database entry the map\ndoes not have yet, for the --layer layers or, without\n--layer, for every one of those layers this map has.");
            Option(help, "--sea", "Add the --key regions as sea regions.\nOnly with --layer regions.");
            Option(help, "--dry-run", "List what would be added without changing the map.");
            help.AppendLine();
            help.AppendLine("  The database lists what a map may use, not what it must have: add the swatches");
            help.AppendLine("  the map paints with. --all is a quick start that adds everything the database");
            help.AppendLine("  offers. Regions are read for this campaign map only, from");
            help.AppendLine("  campaign_map_regions; ground types, climates and attritions are game-wide.");
            help.AppendLine("  No pack's table says whether a region is sea, so a new region is added as");
            help.AppendLine("  land unless --sea is given: add sea regions in a run of their own.");
            help.AppendLine("  Needs the game's database, read through RPFM. Swatches the map already has");
            help.AppendLine("  are left alone.");
        }

        protected override void DescribeExamples(StringBuilder help)
        {
            help.AppendLine("-m map.hex --layer ground-types --key forest --key sea_ocean");
            help.AppendLine("-m map.hex --layer regions --all");
            help.AppendLine("-m map.hex --layer regions --key sea_north --key sea_south --sea");
            help.AppendLine("-m map.hex --all --dry-run");
        }
    }
}
