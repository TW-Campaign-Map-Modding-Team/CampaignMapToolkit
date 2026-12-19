using System.Xml.Linq;

namespace CAIME
{
    /// <summary>
    /// A database table as the project reads it, through RPFM or from the Assembly Kit: its schema,
    /// and its records as Assembly Kit data XML.
    /// </summary>
    public sealed class DatabaseTable
    {
        public XmlSchema Schema { get; }
        public XDocument Rows   { get; }

        public DatabaseTable(XmlSchema schema, XDocument rows)
        {
            Schema  = schema;
            Rows    = rows;
        }
    }
}
