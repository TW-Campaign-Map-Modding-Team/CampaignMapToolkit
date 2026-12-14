using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace CAIME
{
    public partial class MapHexEditor
    {
        public enum ChangeOperation
        {
            Create,
            Delete,
            Rename
        }

        public MapHexFile   MapHexFile  { get; private set; }
        public ColourTable  ColourTable { get; private set; }

        public MapHexEditor(MapHexFile mapHexFile, ColourTable colourTable)
        {
            MapHexFile  = mapHexFile;
            ColourTable = colourTable;
        }

        /// <summary>
        /// Whether renaming <paramref name="oldName"/> to <paramref name="newName"/> must be refused
        /// because another entry in <paramref name="lists"/> already has that name: the map would
        /// then hold one key twice. Tells the user why when it does. Renaming an entry to its own
        /// name is not refused.
        /// </summary>
        private static bool IsNameTaken(string entry, string oldName, string newName, params List<string>[] lists)
        {
            if (newName == oldName || lists.Any(list => list.Contains(newName)) == false)
            {
                return false;
            }

            LoggerViewModel.Log($"Cannot rename the {entry} '{oldName}' to '{newName}': the map already has a {entry} named '{newName}'.", LogLevel.Error);
            return true;
        }

        /// <summary>
        /// Warns once a list grows past what its per-hex index field can store. The entry is still
        /// added: map.hex keeps any number of names, and only hexes are limited. The lists are kept
        /// sorted, so the entries past the limit are the last ones by name, and saving fails once a
        /// hex uses one of them.
        /// </summary>
        private static void WarnIfPastFileLimit(int count, int indexBits, string entries)
        {
            int limit = (1 << indexBits) - 1;

            if (count > limit)
            {
                LoggerViewModel.Log(
                    $"The map now has {count} {entries}, but hexes can only use the first {limit}. " +
                    $"Painting hexes with the last {count - limit} by name will make the map fail to save.",
                    LogLevel.Warning);
            }
        }
    }
}
