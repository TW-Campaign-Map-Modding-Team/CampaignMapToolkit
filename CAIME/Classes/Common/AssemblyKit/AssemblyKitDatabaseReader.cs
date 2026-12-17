using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

namespace CAIME.AssemblyKit
{
    /// <summary>
    /// Assembly Kit Integration's database source: reads the tables a project needs from the
    /// Assembly Kit's own export of its database, <c>raw_data\db</c>, which Dave writes. Each table
    /// is two files there: <c>TWaD_&lt;table&gt;.xml</c>, its schema, and <c>&lt;table&gt;.xml</c>,
    /// its records. Nothing is read through RPFM, and no mod is layered over the tables.
    /// </summary>
    public static class AssemblyKitDatabaseReader
    {
        /// <summary>
        /// Reads every table <paramref name="game"/> needs from the Assembly Kit at
        /// <paramref name="assemblyKitPath"/>, keyed by table name. Throws a descriptive exception
        /// when a table's files are missing or unreadable, and
        /// <see cref="OperationCanceledException"/> once <paramref name="stop"/> is cancelled.
        /// </summary>
        public static IReadOnlyDictionary<string, DatabaseTable> Read(GameTemplate game, string assemblyKitPath, CancellationToken stop = default)
        {
            var dbFolder = GetDatabaseFolder(assemblyKitPath);
            if (Directory.Exists(dbFolder) == false)
            {
                throw new DirectoryNotFoundException(
                    $"The Assembly Kit has no database export at {dbFolder}. Check the Assembly Kit path for {game} in Settings > Preferences.");
            }

            var tables = new Dictionary<string, DatabaseTable>(StringComparer.OrdinalIgnoreCase);

            foreach (var table in Rpfm.DatabaseTableProvider.GetRequiredTables(game))
            {
                stop.ThrowIfCancellationRequested();
                tables[table] = ReadTable(dbFolder, table);
            }

            return tables;
        }

        public static string GetDatabaseFolder(string assemblyKitPath)
        {
            return Path.Combine(assemblyKitPath, "raw_data", "db");
        }

        /// <summary>The fields a <c>TWaD_&lt;table&gt;.xml</c> schema lists, in their order.</summary>
        public static XmlSchema ReadSchema(XDocument schemaDocument)
        {
            return new XmlSchema(schemaDocument.Root.Elements("field").Select(field => XmlSchema.CreateField(
                (string)field.Element("name"),
                ParseFieldType((string)field.Element("field_type")),
                (string)field.Element("primary_key") == "1",
                (string)field.Element("default_value"))));
        }

        private static DatabaseTable ReadTable(string dbFolder, string table)
        {
            var schemaPath  = Path.Combine(dbFolder, $"TWaD_{table}.xml");
            var rowsPath    = Path.Combine(dbFolder, $"{table}.xml");

            foreach (var path in new[] { schemaPath, rowsPath })
            {
                if (File.Exists(path) == false)
                {
                    throw new FileNotFoundException($"The Assembly Kit has no {table} table: {path} is missing. Export it from Dave.", path);
                }
            }

            return new DatabaseTable(ReadSchema(XDocument.Load(schemaPath)), XDocument.Load(rowsPath));
        }

        private static XmlSchemaFieldType ParseFieldType(string fieldType)
        {
            switch (fieldType?.ToLowerInvariant())
            {
                case "yesno":       return XmlSchemaFieldType.YesNo;
                case "autonumber":  return XmlSchemaFieldType.AutoNumber;
                case "integer":     return XmlSchemaFieldType.Integer;
                case "single":      return XmlSchemaFieldType.Single;
                case "double":      return XmlSchemaFieldType.Double;
                default:            return XmlSchemaFieldType.Text;
            }
        }
    }
}
