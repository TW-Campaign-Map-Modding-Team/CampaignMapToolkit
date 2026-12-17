using System.Collections.Generic;
using System.Linq;
using CAIME.Models;
using CAIME.Tests.Helpers;
using CAIME.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CAIME.Tests.Unit
{
    /// <summary>
    /// Covers <see cref="DatabaseSwatches"/> and the Database Importer window's view models: what the
    /// database offers against what the map has, staging adds and removals, and applying them to the
    /// map. The database is only ever read.
    /// </summary>
    [TestClass]
    public class DatabaseSwatchesTests
    {
        // The harness map: land regions land_a, land_b; sea region sea_a; ground types grassland,
        // forest (land) and ocean (sea); climate temperate; attrition none; area of interest none.
        // The database's campaign_map_regions puts land_a, land_c and sea_a on the map; the regions
        // table also has other_map_region, on another map. land_b is in neither.
        private static DatabaseViewModel Database()
        {
            var associated = new List<DBRegion>
            {
                new DBRegion { Key = "land_a" },
                new DBRegion { Key = "land_c" },
                new DBRegion { Key = "sea_a", IsSea = true },
            };

            return new DatabaseViewModel
            {
                CachedRegions    = associated,
                CachedAllRegions = associated.Concat(new[] { new DBRegion { Key = "other_map_region" } }).ToList(),
                CachedGroundTypes = new List<DBGroundType>
                {
                    new DBGroundType { Key = "forest" },
                    new DBGroundType { Key = "grassland" },
                    new DBGroundType { Key = "mountain" },
                    new DBGroundType { Key = "ocean", IsSea = true },
                    new DBGroundType { Key = "sea_lake", IsSea = true },
                },
                CachedClimates        = new List<DBClimate>   { new DBClimate { Key = "temperate" }, new DBClimate { Key = "desert" } },
                CachedAttritions      = new List<DBAttrition> { new DBAttrition { Key = "none" } },
                // campaign_map_areas_of_interest: none and aoi_here on this map, aoi_elsewhere on another.
                CachedAreasOfInterest    = new List<DBAreaOfInterest> { new DBAreaOfInterest { Key = "none" }, new DBAreaOfInterest { Key = "aoi_here" } },
                CachedAllAreasOfInterest = new List<DBAreaOfInterest>
                {
                    new DBAreaOfInterest { Key = "none" }, new DBAreaOfInterest { Key = "aoi_here" }, new DBAreaOfInterest { Key = "aoi_elsewhere" },
                },
            };
        }

        private static readonly LayerType[] AllLayers =
        {
            LayerType.Regions, LayerType.GroundTypes, LayerType.Climates, LayerType.Attritions, LayerType.AreasOfInterest, LayerType.Roads,
        };

        private static DatabaseSwatchesLayerViewModel Tab(DatabaseSwatchesViewModel viewModel, LayerType layer)
        {
            return viewModel.Tabs.Single(t => t.Layer == layer);
        }

        [TestMethod]
        public void HexCounts_CountTheHexesPaintedWithEachSwatch()
        {
            var map = MapHexHarness.BuildGrid(4, 2, hex => hex.ClimateIndex = (sbyte)(hex.Index < 3 ? 0 : Hex.INVALID_CLIMATE_INDEX));

            var counts = DatabaseSwatches.HexCounts(map, LayerType.Climates);

            Assert.AreEqual(3, counts["temperate"]);
            Assert.AreEqual(1, counts.Count);
        }

        [TestMethod]
        public void Tabs_AreTheDatabaseLayersTheMapHas()
        {
            var map = MapHexHarness.BuildGrid(2, 2);

            var viewModel = new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null),
                                                          new[] { LayerType.Roads, LayerType.Climates, LayerType.Regions });

            CollectionAssert.AreEqual(new[] { LayerType.Regions, LayerType.Climates }, viewModel.Tabs.Select(t => t.Layer).ToList());
        }

        [TestMethod]
        public void DatabaseList_ListsEveryEntry_AndMarksTheOnesTheMapHas()
        {
            var map  = MapHexHarness.BuildGrid(2, 2);
            var tab  = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.GroundTypes);

            CollectionAssert.AreEqual(new[] { "forest", "grassland", "mountain", "ocean", "sea_lake" }, tab.DatabaseEntries.Select(e => e.Key).ToList());
            CollectionAssert.AreEqual(new[] { "forest", "grassland", "ocean" }, tab.DatabaseEntries.Where(e => e.IsInMap).Select(e => e.Key).ToList());
            Assert.IsFalse(tab.HasChanges);
        }

        [TestMethod]
        public void Add_StagesAnAddition_AndDiscardingItUndoesThat()
        {
            var map   = MapHexHarness.BuildGrid(2, 2);
            var tab   = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.GroundTypes);
            var entry = tab.DatabaseEntries.Single(e => e.Key == "sea_lake");

            tab.Add(new[] { entry });

            var added = tab.Changes.Single();
            Assert.AreEqual("sea_lake", added.Key);
            Assert.IsTrue(added.IsAddition);
            Assert.IsTrue(added.IsSea);
            Assert.IsTrue(entry.IsInMap);
            Assert.AreEqual(3, tab.MapSwatches.Count, "The map list shows the map as it is now.");
            Assert.AreEqual(5, tab.DatabaseEntries.Count, "The database list never changes.");

            tab.Discard(new[] { added });

            Assert.IsFalse(entry.IsInMap);
            Assert.IsFalse(tab.HasChanges);
        }

        [TestMethod]
        public void Add_SkipsEntriesTheMapAlreadyHas()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.GroundTypes);

            tab.Add(tab.DatabaseEntries);

            CollectionAssert.AreEquivalent(new[] { "mountain", "sea_lake" }, tab.PendingAdds.Select(s => s.Key).ToList());
            Assert.AreEqual(2, tab.Changes.Count);
        }

        [TestMethod]
        public void AddingBackASwatchBeingRemoved_DropsTheRemoval()
        {
            var map = MapHexHarness.BuildGrid(2, 2, hex => hex.ClimateIndex = 0);
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.Climates);
            var own = tab.MapSwatches.Single(s => s.Key == "temperate");

            tab.Remove(new[] { own });
            Assert.AreEqual("temperate", tab.PendingRemovals.Single().Key);
            Assert.AreEqual(4, tab.PendingRemovals.Single().HexCount);
            Assert.IsTrue(own.IsPendingRemoval);
            Assert.IsFalse(tab.DatabaseEntries.Single(e => e.Key == "temperate").IsInMap);

            tab.Add(tab.DatabaseEntries.Where(e => e.Key == "temperate"));

            Assert.IsFalse(own.IsPendingRemoval);
            Assert.IsTrue(tab.DatabaseEntries.Single(e => e.Key == "temperate").IsInMap);
            Assert.IsFalse(tab.HasChanges, "Adding back a swatch being removed drops the removal, rather than adding it again.");
        }

        [TestMethod]
        public void MapSwatchesNotInTheDatabase_AreMarked_AndCanBeRemoved()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.Regions);

            var landB = tab.MapSwatches.Single(s => s.Key == "land_b");
            Assert.IsFalse(landB.IsInDatabase);
            StringAssert.Contains(landB.Note, "not in the database");

            tab.Remove(new[] { landB });

            Assert.AreEqual("land_b", tab.PendingRemovals.Single().Key);
            Assert.IsFalse(tab.DatabaseEntries.Any(e => e.Key == "land_b"), "Removing never adds to the database list.");
        }

        [TestMethod]
        public void RegionsTab_ListsTheWholeRegionsTable_AndHighlightsThisMapsRows()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.Regions);

            CollectionAssert.AreEquivalent(new[] { "land_a", "land_c", "other_map_region", "sea_a" }, tab.DatabaseEntries.Select(e => e.Key).ToList());
            CollectionAssert.AreEquivalent(new[] { "land_a", "land_c", "sea_a" }, tab.DatabaseEntries.Where(e => e.IsAssociated).Select(e => e.Key).ToList());
            Assert.IsTrue(tab.HasAssociatedEntries);
            Assert.IsFalse(Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.GroundTypes).HasAssociatedEntries);
        }

        [TestMethod]
        public void RegionsTab_AddAllShownIsOff_AndAddAllAssociatedAddsOnlyThisMapsRegions()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.Regions);

            Assert.IsFalse(tab.AddAllCommand.CanExecute(null));
            Assert.IsTrue(tab.AddAssociatedCommand.CanExecute(null));

            tab.AddAssociatedCommand.Execute(null);

            CollectionAssert.AreEqual(new[] { "land_c" }, tab.PendingAdds.Select(c => c.Key).ToList());
        }

        [TestMethod]
        public void HideUnassociated_IsOffAtFirst_AndShowsOnlyThisMapsEntries()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.Regions);

            Assert.IsFalse(tab.HideUnassociated);
            Assert.AreEqual(4, tab.DatabaseEntriesView.Cast<DatabaseEntryItem>().Count());

            tab.HideUnassociated = true;

            CollectionAssert.AreEquivalent(new[] { "land_a", "land_c", "sea_a" },
                                           tab.DatabaseEntriesView.Cast<DatabaseEntryItem>().Select(e => e.Key).ToList());
        }

        [TestMethod]
        public void AreasOfInterestTab_ListsEveryMapsAreas_AndWorksLikeTheRegionsTab()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.AreasOfInterest);

            CollectionAssert.AreEquivalent(new[] { "aoi_elsewhere", "aoi_here", "none" }, tab.DatabaseEntries.Select(e => e.Key).ToList());
            CollectionAssert.AreEquivalent(new[] { "aoi_here", "none" }, tab.DatabaseEntries.Where(e => e.IsAssociated).Select(e => e.Key).ToList());
            Assert.IsTrue(tab.DatabaseEntries.Single(e => e.Key == "aoi_elsewhere").IsUnassociated);
            Assert.AreEqual("campaign_map_areas_of_interest", tab.AssociationTable);
            Assert.IsFalse(tab.AddAllCommand.CanExecute(null));

            tab.AddAssociatedCommand.Execute(null);
            CollectionAssert.AreEqual(new[] { "aoi_here" }, tab.PendingAdds.Select(c => c.Key).ToList());
            Assert.IsFalse(tab.PendingAdds.Single().CanChooseSea);

            tab.HideUnassociated = true;
            Assert.IsFalse(tab.DatabaseEntriesView.Cast<DatabaseEntryItem>().Any(e => e.Key == "aoi_elsewhere"));
        }

        [TestMethod]
        public void AMapAreaOfInterestFromAnotherMap_IsMarked()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            MapHexHarness.SetProperty(map, nameof(MapHexFile.AreasOfInterest), new List<string> { "aoi_elsewhere", "none" });
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.AreasOfInterest);

            StringAssert.Contains(tab.MapSwatches.Single(s => s.Key == "aoi_elsewhere").Note, "not in campaign_map_areas_of_interest for this map");
            StringAssert.Contains(tab.Summary, "1 in the map are not among this map's rows");
        }

        [TestMethod]
        public void AMapThatListsAKeyTwice_StillOpens()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            MapHexHarness.SetProperty(map, nameof(MapHexFile.Climates), new List<string> { "temperate", "temperate" });

            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.Climates);

            Assert.AreEqual(2, tab.MapSwatches.Count);
            tab.Remove(tab.MapSwatches.Take(1));
            Assert.AreEqual(1, tab.PendingRemovals.Count());
        }

        [TestMethod]
        public void AMapRegionFromAnotherMap_IsMarkedAsNotInCampaignMapRegions()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            MapHexHarness.SetProperty(map, nameof(MapHexFile.LandRegions), new List<string> { "land_a", "other_map_region" });
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.Regions);

            var other = tab.MapSwatches.Single(s => s.Key == "other_map_region");
            Assert.IsFalse(other.IsInDatabase);
            StringAssert.Contains(other.Note, "not in campaign_map_regions");
        }

        [TestMethod]
        public void NewRegions_LetTheModderChooseSea_AndOtherAdditionsDoNot()
        {
            var map     = MapHexHarness.BuildGrid(2, 2);
            var vm      = new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers);
            var regions = Tab(vm, LayerType.Regions);
            var ground  = Tab(vm, LayerType.GroundTypes);

            regions.Add(regions.DatabaseEntries.Where(e => e.Key == "land_c"));
            ground.Add(ground.DatabaseEntries.Where(e => e.Key == "sea_lake"));

            var region = regions.Changes.Single();
            Assert.IsTrue(region.CanChooseSea);
            Assert.IsFalse(region.IsSea, "No pack's table says, so a new region starts as land.");
            region.IsSea = true;
            Assert.IsTrue(regions.PendingAdds.Single().IsSea);

            Assert.IsFalse(ground.Changes.Single().CanChooseSea, "The database says which ground types are sea.");
            Assert.IsTrue(ground.Changes.Single().IsSea);
        }

        [TestMethod]
        public void RemoveUnused_StagesEverySwatchNoHexIsPaintedWith()
        {
            var map = MapHexHarness.BuildGrid(2, 2, hex => hex.GroundTypeIndex = 0);
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.GroundTypes);

            tab.RemoveUnusedCommand.Execute(null);

            CollectionAssert.AreEquivalent(new[] { "forest", "ocean" }, tab.PendingRemovals.Select(c => c.Key).ToList());
            Assert.IsFalse(tab.RemoveUnusedCommand.CanExecute(null), "Nothing unused is left to remove.");
        }

        [TestMethod]
        public void RegionsSummary_ReportsWhereTheMapAndCampaignMapRegionsDiffer()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.Regions);

            StringAssert.Contains(tab.Summary, "1 of them will not be in the map, and 1 region(s) in the map will not be among them");

            tab.Add(tab.DatabaseEntries.Where(e => e.Key == "other_map_region"));
            StringAssert.Contains(tab.Summary, "2 region(s) in the map will not be among them");

            tab.Discard(tab.Changes);
            tab.AddAssociatedCommand.Execute(null);
            tab.Remove(tab.MapSwatches.Where(s => s.IsInDatabase == false));

            StringAssert.Contains(tab.Summary, "will match");
        }

        [TestMethod]
        public void DiscardingARemoval_LeavesTheMapsSwatchAlone()
        {
            var map   = MapHexHarness.BuildGrid(2, 2);
            var tab   = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.GroundTypes);
            var ocean = tab.MapSwatches.Single(s => s.Key == "ocean");

            tab.Remove(new[] { ocean });
            tab.Discard(tab.Changes);

            Assert.IsFalse(ocean.IsPendingRemoval);
            Assert.IsTrue(tab.DatabaseEntries.Single(e => e.Key == "ocean").IsInMap);
            Assert.IsFalse(tab.HasChanges);
        }

        [TestMethod]
        public void Filter_NarrowsTheDatabaseList_AndAddAllShownAddsOnlyThose()
        {
            var map = MapHexHarness.BuildGrid(2, 2);
            var tab = Tab(new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers), LayerType.GroundTypes);

            tab.Filter = "LAKE";
            tab.AddAllCommand.Execute(null);

            CollectionAssert.AreEqual(new[] { "sea_lake" }, tab.PendingAdds.Select(s => s.Key).ToList());
        }

        [TestMethod]
        public void Apply_RemovesThenAddsOnTheMap_AndPaintedRemovalsNameTheUsedOnes()
        {
            var map       = MapHexHarness.BuildGrid(2, 2, hex => hex.ClimateIndex = 0);
            var viewModel = new DatabaseSwatchesViewModel(Database(), map, new MapHexEditor(map, null), AllLayers);

            var climates = Tab(viewModel, LayerType.Climates);
            climates.Remove(climates.MapSwatches.ToList());
            climates.Add(climates.DatabaseEntries.Where(e => e.Key == "desert"));

            var groundTypes = Tab(viewModel, LayerType.GroundTypes);
            groundTypes.Add(groundTypes.DatabaseEntries.Where(e => e.Key == "sea_lake"));

            Assert.AreEqual("temperate", viewModel.PaintedRemovals.Single().Key);
            Assert.AreEqual(4, viewModel.PaintedRemovals.Single().HexCount);

            viewModel.Apply();

            CollectionAssert.AreEqual(new[] { "desert" }, map.Climates);
            CollectionAssert.Contains(map.SeaGroundTypes, "sea_lake");
            Assert.IsTrue(map.HexData.All(h => h.ClimateIndex == Hex.INVALID_CLIMATE_INDEX), "Removing a swatch leaves its hexes with none.");
        }
    }
}
