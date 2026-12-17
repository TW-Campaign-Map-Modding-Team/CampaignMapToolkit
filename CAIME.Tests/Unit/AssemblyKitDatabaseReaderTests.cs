using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using CAIME.AssemblyKit;
using CAIME.Tests.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CAIME.Tests.Unit
{
    /// <summary>
    /// Unit tests for <see cref="AssemblyKitDatabaseReader"/>, Assembly Kit Integration's database
    /// source: every table comes from the Assembly Kit's raw_data\db, schema and records both.
    /// </summary>
    [TestClass]
    public class AssemblyKitDatabaseReaderTests
    {
        private const string CAMPAIGN_MAP = "test_campaign";

        // A map with no regions: every region reads as land.
        private static readonly IReadOnlyDictionary<string, bool> NoRegions = new Dictionary<string, bool>();

        private string _assemblyKitPath;

        [TestInitialize]
        public void Setup()
        {
            _assemblyKitPath = MapHexHarness.CreateTempDir("caime_assembly_kit");
        }

        [TestCleanup]
        public void Cleanup()
        {
            MapHexHarness.DeleteTempDir(_assemblyKitPath);
        }

        [TestMethod]
        public void ReadSchema_ReadsEachFieldsNameTypeKeyAndDefault()
        {
            var schema = AssemblyKitDatabaseReader.ReadSchema(FakeAssemblyKit.Schema("test",
                new FakeAssemblyKit.Field("key", "text", true),
                new FakeAssemblyKit.Field("cost", "integer", false, "7"),
                new FakeAssemblyKit.Field("threshold", "double", false, "0.25"),
                new FakeAssemblyKit.Field("index", "autonumber", true),
                new FakeAssemblyKit.Field("shown", "yesno", false, "true"),
                new FakeAssemblyKit.Field("hidden", "yesno", false, "false")));

            Assert.AreEqual(6, schema.GetFieldsCount());

            Assert.AreEqual("key", schema.GetField(0).Name);
            Assert.AreEqual(XmlSchemaFieldType.Text, schema.GetField(0).Type);
            Assert.AreEqual(1, schema.GetField(0).PrimaryKey);

            Assert.AreEqual(XmlSchemaFieldType.Integer, schema.GetField(1).Type);
            Assert.AreEqual(0, schema.GetField(1).PrimaryKey);
            Assert.AreEqual(7, schema.GetField(1).DefaultValue);

            Assert.AreEqual(XmlSchemaFieldType.Double, schema.GetField(2).Type);
            Assert.AreEqual(0.25, schema.GetField(2).DefaultValue);

            Assert.AreEqual(XmlSchemaFieldType.AutoNumber, schema.GetField(3).Type);
            Assert.AreEqual(1, schema.GetField(3).PrimaryKey);

            // Dave writes a yes/no default as "true" or "false", not "1" or "0".
            Assert.AreEqual(XmlSchemaFieldType.YesNo, schema.GetField(4).Type);
            Assert.AreEqual(true, schema.GetField(4).DefaultValue);
            Assert.AreEqual(false, schema.GetField(5).DefaultValue);
        }

        [TestMethod]
        public void Read_ReadsEveryRequiredTable()
        {
            FakeAssemblyKit.WriteWarhammer3Database(_assemblyKitPath, CAMPAIGN_MAP);

            var tables = AssemblyKitDatabaseReader.Read(GameTemplate.Warhammer3, _assemblyKitPath, NoRegions);

            foreach (var table in Rpfm.DatabaseTableProvider.GetRequiredTables(GameTemplate.Warhammer3))
            {
                Assert.IsTrue(tables.ContainsKey(table), $"{table} was not read.");
            }

        }

        // The map decides which regions are sea, as on the RPFM read, whatever the Assembly Kit's
        // regions.is_sea says: the fake Assembly Kit has test_region as sea.
        [TestMethod]
        public void Read_TakesIsSeaFromTheMap()
        {
            FakeAssemblyKit.WriteWarhammer3Database(_assemblyKitPath, CAMPAIGN_MAP);

            var asLand = AssemblyKitDatabaseReader.Read(GameTemplate.Warhammer3, _assemblyKitPath,
                new Dictionary<string, bool> { ["test_region"] = false });
            var asSea = AssemblyKitDatabaseReader.Read(GameTemplate.Warhammer3, _assemblyKitPath,
                new Dictionary<string, bool> { ["test_region"] = true });

            Assert.AreEqual("0", RegionIsSea(asLand), "A land region on the map is land.");
            Assert.AreEqual("1", RegionIsSea(asSea), "A sea region on the map is sea.");
            Assert.AreEqual("0", RegionIsSea(AssemblyKitDatabaseReader.Read(GameTemplate.Warhammer3, _assemblyKitPath, NoRegions)),
                "A region the map does not have is land.");
        }

        // Some Assembly Kit's regions table may have no is_sea; the field is added, as the RPFM read adds it.
        [TestMethod]
        public void Read_WithNoIsSeaField_AddsIt()
        {
            FakeAssemblyKit.WriteWarhammer3Database(_assemblyKitPath, CAMPAIGN_MAP);
            FakeAssemblyKit.WriteTable(_assemblyKitPath, Constants.TABLE_REGIONS,
                new[] { new FakeAssemblyKit.Field("key", "text", true), new FakeAssemblyKit.Field("r", "integer"),
                        new FakeAssemblyKit.Field("g", "integer"), new FakeAssemblyKit.Field("b", "integer") },
                new Dictionary<string, string> { ["key"] = "test_region", ["r"] = "1", ["g"] = "2", ["b"] = "3" });

            var tables = AssemblyKitDatabaseReader.Read(GameTemplate.Warhammer3, _assemblyKitPath,
                new Dictionary<string, bool> { ["test_region"] = true });

            Assert.IsTrue(tables[Constants.TABLE_REGIONS].Schema.Fields.Exists(field => field.Name == "is_sea"), "is_sea must be in the schema.");
            Assert.AreEqual("1", RegionIsSea(tables));
        }

        private static string RegionIsSea(IReadOnlyDictionary<string, DatabaseTable> tables)
        {
            return (string)tables[Constants.TABLE_REGIONS].Rows.Root.Element(Constants.TABLE_REGIONS).Element("is_sea");
        }

        [TestMethod]
        public void Read_WithATableMissing_NamesIt()
        {
            FakeAssemblyKit.WriteWarhammer3Database(_assemblyKitPath, CAMPAIGN_MAP);
            File.Delete(Path.Combine(AssemblyKitDatabaseReader.GetDatabaseFolder(_assemblyKitPath), $"{Constants.TABLE_CLIMATES}.xml"));

            var ex = Assert.ThrowsException<FileNotFoundException>(
                () => AssemblyKitDatabaseReader.Read(GameTemplate.Warhammer3, _assemblyKitPath, NoRegions));

            StringAssert.Contains(ex.Message, Constants.TABLE_CLIMATES);
        }

        [TestMethod]
        public void Read_WithNoDatabaseExport_Throws()
        {
            Assert.ThrowsException<DirectoryNotFoundException>(
                () => AssemblyKitDatabaseReader.Read(GameTemplate.Warhammer3, _assemblyKitPath, NoRegions));
        }

        [TestMethod]
        public void Read_OnceStopped_Throws()
        {
            FakeAssemblyKit.WriteWarhammer3Database(_assemblyKitPath, CAMPAIGN_MAP);

            using (var stop = new CancellationTokenSource())
            {
                stop.Cancel();
                Assert.ThrowsException<System.OperationCanceledException>(
                    () => AssemblyKitDatabaseReader.Read(GameTemplate.Warhammer3, _assemblyKitPath, NoRegions, stop.Token));
            }
        }

        // The tables load into the project as RPFM's do, with the regions on this map, is_sea from the
        // map and a missing yes/no field taking the schema's default.
        [TestMethod]
        public void Read_LoadsIntoAProject()
        {
            var mapDir = MapHexHarness.CreateTempDir("caime_assembly_kit_map");
            try
            {
                FakeAssemblyKit.WriteWarhammer3Database(_assemblyKitPath, CAMPAIGN_MAP);
                MapHexFile.CreateMapHex(mapDir, "map", "warhammer3", CAMPAIGN_MAP, 8, 6, 0x14);

                var project = new Project();
                Assert.IsTrue(project.Open(Path.Combine(mapDir, "map.hex")), "Precondition: the map should open.");

                Assert.IsTrue(project.LoadDatabase(AssemblyKitDatabaseReader.Read(GameTemplate.Warhammer3, _assemblyKitPath, NoRegions)),
                    "The Assembly Kit's tables should load.");

                var database = project.Database;
                Assert.AreEqual(1, database.CachedRegions.Count);
                Assert.AreEqual("test_region", database.CachedRegions[0].Key);
                Assert.IsFalse(database.CachedRegions[0].IsSea, "is_sea comes from the map, which does not have the region.");
                Assert.AreEqual(Utility.ToRgba(10, 20, 30), database.CachedRegions[0].Colour);
                Assert.AreEqual("test_campaign_key", database.CampaignName);
                Assert.AreEqual(1, database.CachedRoads.Count);
                Assert.AreEqual(1, database.CachedAreasOfInterest.Count);
                Assert.AreEqual(1, database.CachedRegionsToProvinces.Count);
                Assert.AreEqual(true, database.GetTable(Constants.TABLE_CAMPAIGN_MAP_ATTRITIONS).Rows[0]["show_vfx"],
                    "A yes/no field a record leaves out takes its default, \"true\" here.");
            }
            finally
            {
                MapHexHarness.DeleteTempDir(mapDir);
            }
        }
    }
}
