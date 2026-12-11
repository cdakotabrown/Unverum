using System;
using System.IO;

namespace Unverum
{
    /// <summary>
    /// Build wipes several folders before copying mods in. These checks make sure each folder
    /// really is the one Unverum manages, so a wrong or stale path in Config.json (e.g. after a
    /// game was moved) can never make Build delete an unrelated folder.
    /// </summary>
    public static class BuildPathGuard
    {
        /// <summary>…\Content\Paks\~mods (every game's setup produces exactly this shape).</summary>
        public static bool IsModsFolder(string path) =>
            HasShape(path, "~mods", "Paks");

        /// <summary>…\Paks\LogicMods, the UE4SS Blueprint mods folder next to ~mods.</summary>
        public static bool IsLogicModsFolder(string path) =>
            HasShape(path, "LogicMods", "Paks");

        /// <summary>…\Binaries\Win64\Mods, the UE4SS Lua mods folder.</summary>
        public static bool IsUe4ssModsFolder(string path) =>
            HasShape(path, "Mods", "Win64") && LeafName(Parent(Parent(path))).Equals("Binaries", StringComparison.OrdinalIgnoreCase);

        /// <summary>…\Binaries\Win64, where UE4SS's loader DLLs live.</summary>
        public static bool IsWin64Folder(string path) =>
            HasShape(path, "Win64", "Binaries");

        /// <summary>…\Unverum Mods\exefs, the Switch patches folder Unverum creates.</summary>
        public static bool IsSwitchPatchesFolder(string path) =>
            HasShape(path, "exefs", "Unverum Mods");

        /// <summary>…\Unverum Mods\romfs\Project\Content\Sound for Switch builds.</summary>
        public static bool IsSwitchSoundFolder(string path) =>
            HasShape(path, "Sound", "Content") && Normalize(path).Contains($"{Path.DirectorySeparatorChar}Unverum Mods{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

        /// <summary>{Project}\Mods for Sparking! ZERO's mod loader: a "Mods" folder whose sibling is the project's Content folder.</summary>
        public static bool IsProjectModsFolder(string path, string modsFolder) =>
            IsModsFolder(modsFolder)
            && LeafName(path).Equals("Mods", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Normalize(Parent(path)), Normalize(Parent(Parent(Parent(modsFolder)))), StringComparison.OrdinalIgnoreCase);

        private static bool HasShape(string path, string leaf, string parentLeaf)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            var full = Normalize(path);
            if (IsRoot(full))
                return false;
            var parent = Parent(full);
            return LeafName(full).Equals(leaf, StringComparison.OrdinalIgnoreCase)
                && parent != null && !IsRoot(parent)
                && LeafName(parent).Equals(parentLeaf, StringComparison.OrdinalIgnoreCase);
        }

        private static string Normalize(string path)
        {
            try
            {
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            }
            catch
            {
                return path;
            }
        }

        private static bool IsRoot(string path) =>
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path) ?? ""), path, StringComparison.OrdinalIgnoreCase);

        private static string Parent(string path) =>
            string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));

        private static string LeafName(string path) =>
            string.IsNullOrEmpty(path) ? "" : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
    }
}
