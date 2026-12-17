using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using CAIME.AssemblyKit;

namespace CAIME.Tests.Helpers
{
    /// <summary>
    /// Writes an Assembly Kit database export, <c>raw_data\db</c>, laid out as Dave writes it: a
    /// <c>TWaD_&lt;table&gt;.xml</c> schema and a <c>&lt;table&gt;.xml</c> of records for each table.
    /// </summary>
    internal static class FakeAssemblyKit
    {
        /// <summary>A schema field: its name, Dave's type for it, and its default, if it has one.</summary>
        public sealed class Field
        {
            public string Name;
            public string Type;
            public bool   IsPrimaryKey;
            public string DefaultValue;

            public Field(string name, string type, bool isPrimaryKey = false, string defaultValue = null)
            {
                Name            = name;
                Type            = type;
                IsPrimaryKey    = isPrimaryKey;
                DefaultValue    = defaultValue;
            }
        }

        public static XDocument Schema(string table, params Field[] fields)
        {
            return new XDocument(new XElement("root",
                new XElement("edit_uuid", "00000000-0000-0000-0000-000000000000"),
                fields.Select(field => new XElement("field",
                    new XElement("primary_key", field.IsPrimaryKey ? "1" : "0"),
                    new XElement("name", field.Name),
                    new XElement("field_type", field.Type),
                    field.DefaultValue == null ? null : new XElement("default_value", field.DefaultValue)))));
        }

        public static void WriteTable(string assemblyKitPath, string table, Field[] fields, params Dictionary<string, string>[] rows)
        {
            var dbFolder = AssemblyKitDatabaseReader.GetDatabaseFolder(assemblyKitPath);
            Directory.CreateDirectory(dbFolder);

            Schema(table, fields).Save(Path.Combine(dbFolder, $"TWaD_{table}.xml"));

            new XDocument(new XElement("dataroot",
                rows.Select(row => new XElement(table, row.Select(cell => new XElement(cell.Key, cell.Value))))))
                .Save(Path.Combine(dbFolder, $"{table}.xml"));
        }

        /// <summary>
        /// Every table a Warhammer 3 project needs, holding one region on
        /// <paramref name="campaignMapName"/>: <c>test_region</c>, coloured 10, 20, 30, which the
        /// Assembly Kit's own is_sea calls sea.
        /// The one attrition row leaves out <c>show_vfx</c>, whose default is "true".
        /// </summary>
        public static void WriteWarhammer3Database(string assemblyKitPath, string campaignMapName)
        {
            WriteTable(assemblyKitPath, Constants.TABLE_REGIONS,
                new[] { new Field("key", "text", true), new Field("r", "integer", false, "0"), new Field("g", "integer", false, "0"),
                        new Field("b", "integer", false, "0"), new Field("is_sea", "yesno", false, "false") },
                Row("key", "test_region", "r", "10", "g", "20", "b", "30", "is_sea", "1"));

            WriteTable(assemblyKitPath, Constants.TABLE_CAMPAIGN_MAP_REGIONS,
                new[] { new Field("campaign_map", "text", true), new Field("region", "text", true) },
                Row("campaign_map", campaignMapName, "region", "test_region"));

            WriteTable(assemblyKitPath, Constants.TABLE_CAMPAIGN_GROUND_TYPES,
                new[] { new Field("type", "text", true), new Field("movement_cost", "integer", false, "0"), new Field("is_sea", "yesno", false, "false") },
                Row("type", "test_plains", "movement_cost", "3", "is_sea", "0"));

            WriteTable(assemblyKitPath, Constants.TABLE_CLIMATES,
                new[] { new Field("climate_type", "text", true) },
                Row("climate_type", "test_climate"));

            WriteTable(assemblyKitPath, Constants.TABLE_CAMPAIGN_MAP_ATTRITIONS,
                new[] { new Field("key", "text", true), new Field("type", "text"), new Field("show_vfx", "yesno", false, "true") },
                Row("key", "test_attrition", "type", "terrain_land"));

            WriteTable(assemblyKitPath, Constants.TABLE_CAMPAIGN_MAP_ROADS,
                new[] { new Field("key", "text", true), new Field("campaign", "text"), new Field("threshold", "double"), new Field("movement_cost", "integer") },
                Row("key", "test_road", "campaign", "test_campaign_key", "threshold", "0.5", "movement_cost", "2"));

            WriteTable(assemblyKitPath, Constants.TABLE_CAMPAIGN_MAP_PLAYABLE_AREAS,
                new[] { new Field("mapname", "text"), new Field("index", "autonumber", true), new Field("campaign_key", "text") },
                Row("mapname", campaignMapName, "index", "1", "campaign_key", "test_campaign_key"));

            WriteTable(assemblyKitPath, Constants.TABLE_REGIONS_TO_PROVINCES,
                new[] { new Field("region", "text", true), new Field("province", "text", true) },
                Row("region", "test_region", "province", "test_province"));

            WriteTable(assemblyKitPath, Constants.TABLE_CAMPAIGN_MAP_AREAS_OF_INTEREST,
                new[] { new Field("key", "text", true), new Field("campaign_map", "text") },
                Row("key", "test_area", "campaign_map", campaignMapName));
        }

        private static Dictionary<string, string> Row(params string[] namesAndValues)
        {
            var row = new Dictionary<string, string>();
            for (int i = 0; i < namesAndValues.Length; i += 2)
            {
                row[namesAndValues[i]] = namesAndValues[i + 1];
            }

            return row;
        }
    }
}
