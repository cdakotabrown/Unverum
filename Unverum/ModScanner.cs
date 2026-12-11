using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Unverum
{
    /// <summary>What's on disk for one mod folder.</summary>
    /// <remarks><c>Complete</c> is false if the folder couldn't be fully read (e.g. mid-extraction); its pak list is then unreliable.</remarks>
    public record ModFolder(string Name, IReadOnlyList<string> Paks, int FileCount, long Bytes, bool Complete = true);

    /// <summary>Everything Refresh needs about a game's Mods folder, gathered in one pass.</summary>
    public record ModScan(IReadOnlyList<ModFolder> Folders, int FileCount, long Bytes)
    {
        private readonly Dictionary<string, ModFolder> byName = Folders.ToDictionary(m => m.Name, StringComparer.Ordinal);
        public IReadOnlyDictionary<string, ModFolder> Mods => byName;
        public bool Contains(string modName) => Mods.ContainsKey(modName);
    }

    /// <summary>
    /// Scans a Mods folder once: every mod is walked a single time (in parallel), collecting its .pak files,
    /// file count and size together. Safe to run off the UI thread; it never touches the mod list.
    /// </summary>
    public static class ModScanner
    {
        public static ModScan Scan(string modsDirectory)
        {
            if (!Directory.Exists(modsDirectory))
                return new ModScan(Array.Empty<ModFolder>(), 0, 0);
            // Files sitting directly in the Mods folder count toward the totals but aren't mods
            var rootFiles = new DirectoryInfo(modsDirectory).EnumerateFiles().ToList();
            var folders = Directory.GetDirectories(modsDirectory);
            var results = new ModFolder[folders.Length];
            Parallel.For(0, folders.Length, i => results[i] = ScanMod(folders[i]));
            return new ModScan(results,
                rootFiles.Count + results.Sum(m => m.FileCount),
                rootFiles.Sum(f => f.Length) + results.Sum(m => m.Bytes));
        }

        private static ModFolder ScanMod(string folder)
        {
            var paks = new List<string>();
            int count = 0;
            long bytes = 0;
            bool complete = true;
            try
            {
                // FileInfo from enumeration already carries the size, so there's no extra disk hit per file
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    count++;
                    bytes += file.Length;
                    if (file.Extension.Equals(".pak", StringComparison.OrdinalIgnoreCase))
                        paks.Add(file.FullName);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // A mod being extracted or deleted mid-scan; the watcher will trigger another refresh
                complete = false;
            }
            return new ModFolder(Path.GetFileName(folder), paks, count, bytes, complete);
        }

        /// <summary>
        /// Brings one mod list in line with the scan: adds new folders (disabled), removes deleted ones,
        /// adds newly found paks (enabled) and drops paks that no longer exist. Returns the names added and removed.
        /// </summary>
        public static (List<string> Added, List<string> Removed) Apply(ModScan scan, IList<Mod> list)
        {
            var added = new List<string>();
            var removed = new List<string>();
            var present = new HashSet<string>(list.Select(m => m.name), StringComparer.Ordinal);
            // Same order as the folders on disk, like before
            foreach (var name in scan.Folders.Select(f => f.Name))
            {
                if (present.Add(name))
                {
                    list.Add(new Mod { name = name, enabled = false });
                    added.Add(name);
                }
            }
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var mod = list[i];
                if (!scan.Mods.TryGetValue(mod.name, out var folder))
                {
                    list.RemoveAt(i);
                    removed.Add(mod.name);
                    continue;
                }
                mod.paks ??= new();
                // Don't drop pak choices based on a partial read
                if (!folder.Complete)
                    continue;
                foreach (var pak in folder.Paks)
                    mod.paks.TryAdd(pak, true); // Enable all paks when first added
                var onDisk = new HashSet<string>(folder.Paks, StringComparer.OrdinalIgnoreCase);
                foreach (var pak in mod.paks.Keys.Where(p => !onDisk.Contains(p)).ToList())
                    mod.paks.Remove(pak);
            }
            removed.Reverse();
            return (added, removed);
        }
    }
}
