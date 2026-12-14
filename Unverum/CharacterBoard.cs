using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unverum
{
    /// <summary>A GameBanana file whose pak contents were indexed by Tools/gbcache (exported to catalog.json).</summary>
    public sealed class CatalogEntry
    {
        [JsonPropertyName("mod_id")] public int ModId { get; set; }
        [JsonPropertyName("file_id")] public int FileId { get; set; }
        [JsonPropertyName("mod")] public string ModName { get; set; }
        [JsonPropertyName("file")] public string FileName { get; set; }
        [JsonPropertyName("size")] public long? Size { get; set; }
        [JsonPropertyName("file_description")] public string FileDescription { get; set; }
        [JsonPropertyName("pak")] public string Pak { get; set; }
        [JsonPropertyName("url")] public string Url { get; set; }
        [JsonPropertyName("preview")] public string Preview { get; set; }
        [JsonPropertyName("submitter")] public string Submitter { get; set; }
        [JsonPropertyName("nsfw")] public bool Nsfw { get; set; }
        /// <summary>Why it may need another mod (GameBanana requirements, description wording), or null.</summary>
        [JsonPropertyName("needs")] public string Needs { get; set; }
        [JsonPropertyName("assets")] public List<string> Assets { get; set; } = new();

        private ModFootprint footprint;
        /// <summary>What this pak replaces. After <see cref="Load"/> only this is kept; the raw <see cref="Assets"/> list is released.</summary>
        [JsonIgnore] public ModFootprint Footprint => footprint ??= ModFootprint.FromAssets(Assets ?? new());

        /// <summary>The 1-click link Unverum handles for this file.</summary>
        [JsonIgnore] public string OneClickLine => $"{OneClickRequest.Scheme}https://gamebanana.com/mmdl/{FileId},Mod,{ModId}";

        public static List<CatalogEntry> Load(string path)
        {
            if (!File.Exists(path))
                return new();
            List<CatalogEntry> entries;
            using (var stream = File.OpenRead(path))
                entries = JsonSerializer.Deserialize<List<CatalogEntry>>(stream) ?? new();
            // The full catalogue repeats ~150k distinct paths about 1.4M times: share one string per path
            // and keep only the footprint, so it costs tens of MB rather than most of a GB.
            var pool = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                entry.footprint = ModFootprint.FromAssets(entry.Assets ?? new(), pool: pool);
                entry.Assets = null;
            }
            return entries;
        }
    }

    /// <summary>One downloadable file of a GameBanana mod (all of its indexed paks together).</summary>
    public sealed class CatalogFile
    {
        public int ModId { get; init; }
        public int FileId { get; init; }
        public string FileName { get; init; }
        public string Description { get; init; }
        public long? Size { get; init; }
        public IReadOnlyList<CatalogEntry> Paks { get; init; }
        public ModFootprint Footprint { get; init; }
        public CatalogMod Mod { get; internal set; }

        /// <summary>Cells of one character this file replaces, in display order.</summary>
        public IReadOnlyList<SlotKey> CellsOf(string character) =>
            SlotMap.CellsOf(character).Where(Footprint.Cells.Contains).ToList();
    }

    /// <summary>A GameBanana mod with its indexed files, as the marketplace lists it.</summary>
    public sealed class CatalogMod
    {
        public int ModId { get; init; }
        public string Name { get; init; }
        public string Url { get; init; }
        public string Preview { get; init; }
        public string Submitter { get; init; }
        public bool Nsfw { get; init; }
        public string Needs { get; init; }
        public IReadOnlyList<CatalogFile> Files { get; init; }

        /// <summary>Every cell of a character that some file of this mod replaces, in display order.</summary>
        public IReadOnlyList<SlotKey> CellsOf(string character)
        {
            var all = Files.SelectMany(f => f.Footprint.Cells).ToHashSet();
            return SlotMap.CellsOf(character).Where(all.Contains).ToList();
        }

        /// <summary>Groups catalogue paks by mod and file.</summary>
        public static List<CatalogMod> Group(IEnumerable<CatalogEntry> entries) =>
            entries.GroupBy(e => e.ModId).Select(g =>
            {
                var first = g.First();
                var mod = new CatalogMod
                {
                    ModId = g.Key, Name = first.ModName, Url = first.Url, Preview = first.Preview, Submitter = first.Submitter,
                    Nsfw = first.Nsfw, Needs = first.Needs,
                    Files = g.GroupBy(e => e.FileId).Select(f => new CatalogFile
                    {
                        ModId = g.Key, FileId = f.Key, FileName = f.First().FileName, Description = f.First().FileDescription,
                        Size = f.First().Size, Paks = f.ToList(),
                        Footprint = ModFootprint.Union(f.Select(p => p.Footprint)),
                    }).OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).ToList(),
                };
                foreach (var file in mod.Files)
                    file.Mod = mod;
                return mod;
            }).ToList();
    }

    /// <summary>What applying a character preset changes.</summary>
    public sealed record PresetPlan(IReadOnlyList<Mod> Enable, IReadOnlyList<Mod> Disable, IReadOnlyList<string> Missing);

    /// <summary>
    /// The installed mods of one game laid out by character cell, plus conflict rules:
    /// two mods conflict when their switched-on paks share a loadable asset path.
    /// </summary>
    public sealed class CharacterBoard
    {
        private readonly List<Mod> mods;
        private readonly Dictionary<Mod, ModFootprint> footprints;
        private readonly HashSet<int> installedIds;
        private readonly List<CatalogEntry> catalog;

        public CharacterBoard(IEnumerable<Mod> mods, Func<Mod, ModFootprint> footprint,
            IEnumerable<CatalogEntry> catalog = null, Func<Mod, int?> gameBananaId = null)
        {
            this.mods = mods.ToList();
            footprints = this.mods.ToDictionary(m => m, m => footprint(m) ?? ModFootprint.Empty);
            installedIds = gameBananaId == null ? new() : this.mods.Select(gameBananaId).Where(i => i != null).Select(i => i.Value).ToHashSet();
            this.catalog = catalog?.ToList() ?? new();
            catalogMods = CatalogMod.Group(this.catalog.Where(c => !installedIds.Contains(c.ModId)));
        }

        private readonly List<CatalogMod> catalogMods;

        /// <summary>Every catalogue file of mods that aren't installed.</summary>
        public IEnumerable<CatalogFile> MarketFiles => catalogMods.SelectMany(m => m.Files);

        /// <summary>GameBanana mods (not installed) with a file that replaces something of this character.</summary>
        public IReadOnlyList<CatalogMod> MarketFor(string character) =>
            catalogMods.Where(m => m.Files.Any(f => f.Footprint.Characters.Contains(character, StringComparer.OrdinalIgnoreCase)))
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>GameBanana files (not installed) that replace something in this cell.</summary>
        public IReadOnlyList<CatalogFile> FilesIn(SlotKey cell) =>
            catalogMods.SelectMany(m => m.Files).Where(f => f.Footprint.Cells.Contains(cell)).ToList();

        /// <summary>Pairs of planned files that replace the same asset.</summary>
        public static IReadOnlyList<(CatalogFile A, CatalogFile B)> PlanClashes(IReadOnlyList<CatalogFile> plan)
        {
            var clashes = new List<(CatalogFile, CatalogFile)>();
            for (var i = 0; i < plan.Count; i++)
                for (var j = i + 1; j < plan.Count; j++)
                    if (plan[i].Footprint.Overlaps(plan[j].Footprint))
                        clashes.Add((plan[i], plan[j]));
            return clashes;
        }

        public ModFootprint FootprintOf(Mod mod) => footprints.TryGetValue(mod, out var f) ? f : ModFootprint.Empty;

        /// <summary>Characters any installed mod or catalogue entry touches, sorted by name.</summary>
        public IReadOnlyList<string> Characters =>
            footprints.Values.SelectMany(f => f.Characters).Concat(catalog.SelectMany(c => c.Footprint.Characters))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>Installed mods (enabled or not) that replace something in this cell, in load order.</summary>
        public IReadOnlyList<Mod> InstalledIn(SlotKey cell) => mods.Where(m => FootprintOf(m).Cells.Contains(cell)).ToList();

        public IReadOnlyList<Mod> EnabledIn(SlotKey cell) => InstalledIn(cell).Where(m => m.enabled).ToList();


        /// <summary>Enabled mods (other than the given one) that would be overwritten by it.</summary>
        public IReadOnlyList<Mod> ConflictsOf(Mod mod) => ConflictsOf(FootprintOf(mod), mod);

        public IReadOnlyList<Mod> ConflictsOf(ModFootprint footprint, Mod except = null) =>
            mods.Where(m => m.enabled && m != except && footprint.Overlaps(FootprintOf(m))).ToList();

        /// <summary>Filled colour slots and parts of a character, from enabled mods.</summary>
        public (int Colors, bool Body, bool Head) Summary(string character)
        {
            var cells = mods.Where(m => m.enabled).SelectMany(m => FootprintOf(m).Cells).Where(c => c.Character == character).ToHashSet();
            return (cells.Count(c => c.Kind == SlotKind.Color && c.Color <= SlotMap.ColorSlots),
                cells.Any(c => c.Kind == SlotKind.Body), cells.Any(c => c.Kind == SlotKind.Head));
        }

        /// <summary>Mods that only touch this character (so a preset can own them).</summary>
        private bool OnlyTouches(Mod mod, string character)
        {
            var chars = FootprintOf(mod).Characters.ToList();
            return chars.Count > 0 && chars.All(c => string.Equals(c, character, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The enabled mods a preset of this character would save.</summary>
        public IReadOnlyList<string> CurrentPreset(string character) =>
            mods.Where(m => m.enabled && FootprintOf(m).Characters.Contains(character, StringComparer.OrdinalIgnoreCase))
                .Select(m => m.name).ToList();

        /// <summary>
        /// Applying a preset enables its mods, disables this character's other enabled mods, and disables
        /// any other enabled mod one of the preset's mods would overwrite.
        /// </summary>
        public PresetPlan PlanPreset(string character, IEnumerable<string> modNames)
        {
            var wanted = new List<Mod>();
            var missing = new List<string>();
            foreach (var name in modNames)
            {
                var mod = mods.FirstOrDefault(m => m.name == name);
                if (mod == null)
                    missing.Add(name);
                else
                    wanted.Add(mod);
            }
            var disable = mods.Where(m => m.enabled && !wanted.Contains(m) && OnlyTouches(m, character)).ToList();
            foreach (var mod in wanted)
                foreach (var clash in ConflictsOf(mod))
                    if (!wanted.Contains(clash) && !disable.Contains(clash))
                        disable.Add(clash);
            return new PresetPlan(wanted.Where(m => !m.enabled).ToList(), disable, missing);
        }
    }
}
