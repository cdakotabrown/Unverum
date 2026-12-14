using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Unverum
{
    /// <summary>What part of a character a cell of the Characters view stands for.</summary>
    public enum SlotKind { Color, AllColors, Body, Head, Hat, Weapon, Fx, Sfx, Voice, Bgm }

    /// <summary>One cell of the Characters view: a colour slot (Color > 0) or a part of one character.</summary>
    public readonly record struct SlotKey(string Character, SlotKind Kind, int Color = 0)
    {
        public string Label => Kind switch
        {
            SlotKind.Color => $"Color {Color:00}",
            SlotKind.AllColors => "All colors",
            SlotKind.Fx => "FX",
            SlotKind.Sfx => "SFX",
            SlotKind.Bgm => "BGM",
            _ => Kind.ToString(),
        };
    }

    /// <summary>
    /// Reads which character slots and parts an asset path replaces, for games laid out like
    /// Guilty Gear -Strive- (RED/Content/Chara/&lt;CODE&gt;/Costume01/...). The rules match
    /// tools/gbcache/strive.py.
    /// </summary>
    public static class SlotMap
    {
        public const int ColorSlots = 16;

        /// <summary>Strive internal character codes and the names used in mod folder names.</summary>
        public static readonly IReadOnlyDictionary<string, string> CharacterNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ABA"] = "ABA", ["ANJ"] = "ANJI", ["ASK"] = "ASUKA", ["AXL"] = "AXL", ["BKN"] = "BAIKEN", ["BED"] = "BEDMAN",
            ["BGT"] = "BRIDGET", ["COS"] = "CHAOS", ["CHP"] = "CHIPP", ["DZY"] = "DIZZY", ["ELP"] = "ELPHELT", ["FAU"] = "FAUST",
            ["GIO"] = "GIO", ["GLD"] = "GOLDLEWIS", ["INO"] = "INO", ["JKO"] = "JACKO", ["USG"] = "JAM", ["JHN"] = "JOHNNY",
            ["KYK"] = "KY", ["LEO"] = "LEO", ["MAY"] = "MAY", ["MLL"] = "MILLIA", ["NAG"] = "NAGO", ["POT"] = "POT", ["RAM"] = "RAM",
            ["SIN"] = "SIN", ["SOL"] = "SOL", ["TST"] = "TESTAMENT", ["UNI"] = "UNIKA", ["VEN"] = "VENOM", ["ZAT"] = "ZATO",
            ["SLY"] = "SLAYER", ["LUC"] = "LUCY",
        };

        // Shared folders under Chara/ that aren't a character
        private static readonly HashSet<string> NotCharacters = new(StringComparer.OrdinalIgnoreCase) { "CMN" };

        private static readonly Regex Chara = new(@"^RED/Content/Chara/([A-Za-z0-9]+)/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ColorDir = new(@"/Costume\d+/Materials?/Color(\d{1,2})/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex BaseDir = new(@"/Costume\d+/Materials?/Base/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CharacterBgm = new(@"^RED/Content/Audio/BGM/\d{3}_([a-z]{3})\.", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Hat = new(@"hat|hood|cap|helmet|halo", RegexOptions.Compiled);
        private static readonly Regex Head = new(@"head|hair|mask|goggle|afro", RegexOptions.Compiled);
        private static readonly Regex Body = new(@"body|siwa|mantle|cloth|thigh", RegexOptions.Compiled);

        public static string CharacterName(string code) =>
            CharacterNames.TryGetValue(code, out var name) ? name : code.ToUpperInvariant();

        /// <summary>Packing filler many paks carry; never counts as a conflict.</summary>
        public static bool IsIgnored(string assetPath)
        {
            var low = assetPath.ToLowerInvariant();
            var name = low.Substring(low.LastIndexOf('/') + 1);
            return name.StartsWith("shaderarchive-") || name.StartsWith("shaderassetinfo-") || name.Contains("assetregistry")
                || Regex.IsMatch(low, @"^(red/)?content/untitled[^/]*$");
        }

        /// <summary>Only cooked assets under RED/ are loaded by the game.</summary>
        public static bool Loads(string assetPath)
        {
            var low = assetPath.ToLowerInvariant();
            return low.StartsWith("red/") && (low.EndsWith(".uasset") || low.EndsWith(".uexp") || low.EndsWith(".ubulk")
                || low.EndsWith(".umap") || low.EndsWith(".awb") || low.EndsWith(".acb"));
        }

        /// <summary>The cell an asset path replaces, or null if it isn't a character slot or part.</summary>
        public static SlotKey? Classify(string assetPath)
        {
            var p = PakIndex.Normalize(assetPath);
            var bgm = CharacterBgm.Match(p);
            if (bgm.Success)
                return new SlotKey(CharacterName(bgm.Groups[1].Value), SlotKind.Bgm);
            var m = Chara.Match(p);
            if (!m.Success || NotCharacters.Contains(m.Groups[1].Value))
                return null;
            var code = m.Groups[1].Value;
            var character = CharacterName(code);
            var low = p.ToLowerInvariant();
            var color = ColorDir.Match(p);
            if (color.Success)
            {
                var slot = int.Parse(color.Groups[1].Value);
                return slot >= 1 ? new SlotKey(character, SlotKind.Color, slot) : null;
            }
            if (BaseDir.IsMatch(p))
                return new SlotKey(character, SlotKind.AllColors);
            if (low.Contains("/mesh/") || low.Contains("/costume01/head/"))
            {
                var stem = Path.GetFileNameWithoutExtension(low.Substring(low.LastIndexOf('/') + 1));
                if (stem.StartsWith(code.ToLowerInvariant() + "w_") || stem.Contains("weapon"))
                    return new SlotKey(character, SlotKind.Weapon);
                if (Hat.IsMatch(stem))
                    return new SlotKey(character, SlotKind.Hat);
                if (low.Contains("/head/") || Head.IsMatch(stem))
                    return new SlotKey(character, SlotKind.Head);
                if (Body.IsMatch(stem))
                    return new SlotKey(character, SlotKind.Body);
                return null;
            }
            if (low.Contains("/common/effect"))
                return new SlotKey(character, SlotKind.Fx);
            if (low.Contains("/common/audio/voice"))
                return new SlotKey(character, SlotKind.Voice);
            if (low.Contains("/common/audio/"))
                return new SlotKey(character, SlotKind.Sfx);
            return null;
        }

        /// <summary>Every cell of one character, in display order.</summary>
        public static IEnumerable<SlotKey> CellsOf(string character)
        {
            for (var i = 1; i <= ColorSlots; i++)
                yield return new SlotKey(character, SlotKind.Color, i);
            foreach (var kind in new[] { SlotKind.Body, SlotKind.Head, SlotKind.Hat, SlotKind.Weapon, SlotKind.AllColors,
                SlotKind.Fx, SlotKind.Sfx, SlotKind.Voice, SlotKind.Bgm })
                yield return new SlotKey(character, kind);
        }
    }

    /// <summary>What one installed mod replaces: its loadable asset paths and the cells they fall in.</summary>
    public sealed class ModFootprint
    {
        public static readonly ModFootprint Empty = new(new HashSet<string>(), new HashSet<SlotKey>(), Array.Empty<string>());

        public IReadOnlySet<string> Assets { get; }
        public IReadOnlySet<SlotKey> Cells { get; }
        /// <summary>Paks that couldn't be read (encrypted, damaged).</summary>
        public IReadOnlyList<string> Unreadable { get; }
        public IEnumerable<string> Characters => Cells.Select(c => c.Character).Distinct();

        public ModFootprint(HashSet<string> assets, HashSet<SlotKey> cells, IReadOnlyList<string> unreadable)
        {
            Assets = assets;
            Cells = cells;
            Unreadable = unreadable;
        }

        /// <summary>Footprint of a set of asset paths (from a pak or from the GameBanana catalogue).</summary>
        /// <param name="pool">Optional: shares one string instance per distinct path across many footprints.</param>
        public static ModFootprint FromAssets(IEnumerable<string> assetPaths, IReadOnlyList<string> unreadable = null,
            Dictionary<string, string> pool = null)
        {
            var assets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cells = new HashSet<SlotKey>();
            foreach (var raw in assetPaths)
            {
                var path = PakIndex.Normalize(raw);
                if (SlotMap.IsIgnored(path) || !SlotMap.Loads(path))
                    continue;
                if (pool != null)
                {
                    if (pool.TryGetValue(path, out var shared))
                        path = shared;
                    else
                        pool[path] = path;
                }
                assets.Add(path);
                if (SlotMap.Classify(path) is SlotKey cell)
                    cells.Add(cell);
            }
            return new ModFootprint(assets, cells, unreadable ?? Array.Empty<string>());
        }

        /// <summary>Footprint of several paks together (one GameBanana file).</summary>
        public static ModFootprint Union(IEnumerable<ModFootprint> parts)
        {
            var assets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cells = new HashSet<SlotKey>();
            var unreadable = new List<string>();
            foreach (var part in parts)
            {
                assets.UnionWith(part.Assets);
                cells.UnionWith(part.Cells);
                unreadable.AddRange(part.Unreadable);
            }
            return new ModFootprint(assets, cells, unreadable);
        }

        public bool Overlaps(ModFootprint other) =>
            Assets.Count <= other.Assets.Count ? Assets.Any(other.Assets.Contains) : other.Assets.Any(Assets.Contains);
    }

    /// <summary>Reads mod footprints from their switched-on paks, caching each pak by path, size and write time.</summary>
    public static class FootprintReader
    {
        private sealed record CachedPak(long Length, DateTime Written, string[] Assets, bool Readable);
        private static readonly ConcurrentDictionary<string, CachedPak> cache = new(StringComparer.OrdinalIgnoreCase);

        public static ModFootprint Read(Mod mod)
        {
            if (mod?.paks == null)
                return ModFootprint.Empty;
            var assets = new List<string>();
            var unreadable = new List<string>();
            foreach (var (pak, on) in mod.paks)
            {
                if (!on || !pak.EndsWith(".pak", StringComparison.OrdinalIgnoreCase))
                    continue;
                var entry = ReadPak(pak);
                if (entry.Readable)
                    assets.AddRange(entry.Assets);
                else
                    unreadable.Add(pak);
            }
            return ModFootprint.FromAssets(assets, unreadable);
        }

        private static CachedPak ReadPak(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                    return new CachedPak(0, default, Array.Empty<string>(), false);
                if (cache.TryGetValue(path, out var hit) && hit.Length == info.Length && hit.Written == info.LastWriteTimeUtc)
                    return hit;
                var listing = PakIndex.List(path);
                var entry = new CachedPak(info.Length, info.LastWriteTimeUtc, listing.AssetPaths.ToArray(), !listing.Encrypted);
                cache[path] = entry;
                return entry;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PakFormatException or ArgumentException)
            {
                return new CachedPak(0, default, Array.Empty<string>(), false);
            }
        }
    }
}
