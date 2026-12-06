using System;
using System.Diagnostics;

namespace CAIME.Models
{
    [DebuggerDisplay("Key: {Key}, Index: {Index}, IsSea: {IsSea}")]
    public class DBRegion
    {
        /// <summary>
        /// The region's 0-based place in the map's combined region list by campaign_map_regions'
        /// <c>index</c> column, which only Pharaoh Dynasties has; -1 for the other games.
        /// </summary>
        public int      Index = -1;
        public int      Colour;
        public bool     IsSea;
        public string   Key;
    }
}
