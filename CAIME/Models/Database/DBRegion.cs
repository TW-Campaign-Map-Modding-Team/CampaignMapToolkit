using System;
using System.Diagnostics;

namespace CAIME.Models
{
    [DebuggerDisplay("Key: {Key}, Index: {Index}, IsSea: {IsSea}")]
    public class DBRegion
    {
        /// <summary>
        /// campaign_map_regions' <c>index</c> for the region, less one: its 0-based place in the
        /// map.hex as the database has it. Null for the games whose table has no such column (all
        /// but Pharaoh); -1 for a row that leaves it at 0, i.e. unset.
        /// </summary>
        public int?     Index;
        public int      Colour;
        public bool     IsSea;
        public string   Key;
    }
}
