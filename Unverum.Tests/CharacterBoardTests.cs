using System.Collections.Generic;
using System.Linq;
using System.Text;
using Unverum;
using Xunit;

public class PakIndexTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"unverum-pak-{Guid.NewGuid():N}");

    public PakIndexTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    private static void WriteString(BinaryWriter w, string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s + "\0");
        w.Write(bytes.Length);
        w.Write(bytes);
    }

    /// <summary>A v3/v4 pak with no data, only an index and a footer.</summary>
    internal static string WritePak(string path, string mount, IEnumerable<string> files, int version = 4, bool encrypted = false)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
        {
            w.Write(new byte[16]); // stand-in for file data
            var indexOffset = ms.Position;
            using var index = new MemoryStream();
            using (var iw = new BinaryWriter(index, Encoding.UTF8, true))
            {
                WriteString(iw, mount);
                var list = files.ToList();
                iw.Write(list.Count);
                foreach (var f in list)
                {
                    WriteString(iw, f);
                    iw.Write(0L); iw.Write(0L); iw.Write(0L); // offset, size, usize
                    iw.Write(0);                              // compression
                    iw.Write(new byte[20]);                   // sha1
                    iw.Write((byte)0); iw.Write(0);           // encrypted, block size
                }
            }
            w.Write(index.ToArray());
            w.Write((byte)(encrypted ? 1 : 0));
            w.Write(0x5A6F12E1u);
            w.Write(version);
            w.Write(indexOffset);
            w.Write(index.Length);
            w.Write(new byte[20]);
        }
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    [Fact]
    public void ListsFilesWithMountPoint()
    {
        var pak = WritePak(Path.Combine(root, "a.pak"), "../../../", new[] { "RED/Content/Chara/MAY/Costume01/Material/Color03/MAY_base.uasset" });

        var listing = PakIndex.List(pak);

        Assert.Equal(4, listing.Version);
        Assert.False(listing.Encrypted);
        Assert.Equal(new[] { "RED/Content/Chara/MAY/Costume01/Material/Color03/MAY_base.uasset" }, listing.AssetPaths);
    }

    [Fact]
    public void EncryptedIndexHasNoFiles()
    {
        var pak = WritePak(Path.Combine(root, "e.pak"), "../../../", new[] { "x.uasset" }, encrypted: true);

        var listing = PakIndex.List(pak);

        Assert.True(listing.Encrypted);
        Assert.Empty(listing.Files);
    }

    [Fact]
    public void NotAPakThrows()
    {
        var path = Path.Combine(root, "junk.pak");
        File.WriteAllBytes(path, new byte[200]);

        Assert.Throws<PakFormatException>(() => PakIndex.List(path));
    }
}

public class SlotMapTests
{
    [Theory]
    [InlineData("RED/Content/Chara/MAY/Costume01/Material/Color03/MAY_base.uasset", "MAY", SlotKind.Color, 3)]
    [InlineData("RED/Content/Chara/Ino/Costume01/Material/Color11/INO_base.uasset", "INO", SlotKind.Color, 11)]
    [InlineData("RED/Content/Chara/RAM/Costume01/Materials/Color02/x.uasset", "RAM", SlotKind.Color, 2)]
    [InlineData("RED/Content/Chara/KYK/Costume01/Material/Base/x.uasset", "KY", SlotKind.AllColors, 0)]
    [InlineData("RED/Content/Chara/MAY/Costume01/Mesh/may_body.uasset", "MAY", SlotKind.Body, 0)]
    [InlineData("RED/Content/Chara/BKN/Costume01/Mesh/bkn_head_high.uexp", "BAIKEN", SlotKind.Head, 0)]
    [InlineData("RED/Content/Chara/BGT/Costume01/Mesh/bgt_hood.uasset", "BRIDGET", SlotKind.Hat, 0)]
    [InlineData("RED/Content/Chara/TST/Costume01/Mesh/tstw_scythe.uasset", "TESTAMENT", SlotKind.Weapon, 0)]
    [InlineData("RED/Content/Chara/ANJ/Common/Effect/x.uasset", "ANJI", SlotKind.Fx, 0)]
    [InlineData("RED/Content/Chara/ELP/Common/Audio/Voice/JPN/0/Default/v.uasset", "ELPHELT", SlotKind.Voice, 0)]
    [InlineData("RED/Content/Chara/GIO/Common/Audio/SE/x.uasset", "GIO", SlotKind.Sfx, 0)]
    [InlineData("RED/Content/Audio/BGM/019_bkn.uasset", "BAIKEN", SlotKind.Bgm, 0)]
    public void ClassifiesStrivePaths(string path, string character, SlotKind kind, int color)
    {
        Assert.Equal(new SlotKey(character, kind, color), SlotMap.Classify(path));
    }

    [Theory]
    [InlineData("RED/Content/Audio/BGM/403_lobby.uasset")]
    [InlineData("RED/Content/UI/FollowList/tex/Face/x.uasset")]
    [InlineData("RED/Content/Chara/CMN/Costume01/Material/Color01/x.uasset")]
    public void NonCharacterPathsHaveNoCell(string path) => Assert.Null(SlotMap.Classify(path));

    [Fact]
    public void FootprintIgnoresFillerAndUnloadableFiles()
    {
        var f = ModFootprint.FromAssets(new[]
        {
            "RED/Content/ShaderArchive-Global-PCD3D_SM5.ushaderbytecode",
            "RED/Content/Untitled.umap",
            "Chara/TST/Costume01/Material/Base/TST_detail.tga",
            "RED/Content/Chara/MAY/Costume01/Material/Color05/MAY_base.uasset",
        });

        Assert.Single(f.Assets);
        Assert.Equal(new[] { new SlotKey("MAY", SlotKind.Color, 5) }, f.Cells);
    }
}

public class CharacterBoardTests
{
    private static readonly Dictionary<Mod, ModFootprint> prints = new();

    private static Mod M(string name, bool enabled, params string[] assets)
    {
        var mod = new Mod { name = name, enabled = enabled, paks = new() };
        prints[mod] = ModFootprint.FromAssets(assets.Select(a => $"RED/Content/Chara/{a}.uasset"));
        return mod;
    }

    private static CharacterBoard Board(params Mod[] mods) => new(mods, m => prints[m]);

    [Fact]
    public void SharedAssetIsAConflictButSameSlotDifferentFileIsNot()
    {
        var a = M("MAY - (slot 03) - A", true, "MAY/Costume01/Material/Color03/MAY_base");
        var b = M("MAY - (slot 03) - B", false, "MAY/Costume01/Material/Color03/MAY_base");
        var c = M("MAY - (slot 03) - C", false, "MAY/Costume01/Material/Color03/MAY_line");
        var board = Board(a, b, c);

        Assert.Equal(new[] { a }, board.ConflictsOf(b));
        Assert.Empty(board.ConflictsOf(c));
        Assert.Equal(new[] { a, b, c }, board.InstalledIn(new SlotKey("MAY", SlotKind.Color, 3)));
        Assert.Equal(new[] { a }, board.EnabledIn(new SlotKey("MAY", SlotKind.Color, 3)));
    }

    [Fact]
    public void SummaryCountsEnabledColorsAndParts()
    {
        var board = Board(
            M("c1", true, "MAY/Costume01/Material/Color01/x"),
            M("c2", true, "MAY/Costume01/Material/Color02/x"),
            M("off", false, "MAY/Costume01/Material/Color04/x"),
            M("body", true, "MAY/Costume01/Mesh/may_body"));

        Assert.Equal((2, true, false), board.Summary("MAY"));
    }

    [Fact]
    public void PresetEnablesItsModsAndDisablesTheCharactersOthersAndConflicts()
    {
        var body = M("MAY - [body] - A", true, "MAY/Costume01/Mesh/may_body");
        var altBody = M("MAY - [body] - B", false, "MAY/Costume01/Mesh/may_body");
        var color = M("MAY - (slot 01) - X", true, "MAY/Costume01/Material/Color01/x");
        var otherChar = M("SOL - (slot 01) - Y", true, "SOL/Costume01/Material/Color01/x");
        var board = Board(body, altBody, color, otherChar);

        var plan = board.PlanPreset("MAY", new[] { "MAY - [body] - B", "Gone" });

        Assert.Equal(new[] { altBody }, plan.Enable);
        Assert.Equal(new[] { body, color }, plan.Disable);
        Assert.Equal(new[] { "Gone" }, plan.Missing);
    }

    [Fact]
    public void CurrentPresetHoldsEnabledModsTouchingTheCharacter()
    {
        var board = Board(
            M("MAY - (slot 01) - X", true, "MAY/Costume01/Material/Color01/x"),
            M("MAY - (slot 02) - off", false, "MAY/Costume01/Material/Color02/x"),
            M("SOL - (slot 01) - Y", true, "SOL/Costume01/Material/Color01/x"));

        Assert.Equal(new[] { "MAY - (slot 01) - X" }, board.CurrentPreset("MAY"));
    }

    [Fact]
    public void MarketSkipsInstalledModsAndFlagsConflicts()
    {
        var mine = M("MAY - (slot 03) - A", true, "MAY/Costume01/Material/Color03/MAY_base");
        mine.paks = new();
        var clash = new CatalogEntry { ModId = 1, FileId = 11, ModName = "Clash", Assets = { "RED/Content/Chara/MAY/Costume01/Material/Color03/MAY_base.uasset" } };
        var free = new CatalogEntry { ModId = 2, FileId = 22, ModName = "Zfree", Assets = { "RED/Content/Chara/MAY/Costume01/Material/Color03/MAY_other.uasset" } };
        var installed = new CatalogEntry { ModId = 3, FileId = 33, ModName = "Have", Assets = { "RED/Content/Chara/MAY/Costume01/Material/Color03/q.uasset" } };
        var board = new CharacterBoard(new[] { mine }, m => prints[m], new[] { clash, free, installed }, _ => 3);

        var list = board.FilesIn(new SlotKey("MAY", SlotKind.Color, 3));

        Assert.Equal(new[] { 11, 22 }, list.Select(f => f.FileId).OrderBy(i => i));
        Assert.Single(board.ConflictsOf(list.Single(f => f.FileId == 11).Footprint));
        Assert.Empty(board.ConflictsOf(list.Single(f => f.FileId == 22).Footprint));
        Assert.Equal("unverum:https://gamebanana.com/mmdl/11,Mod,1", clash.OneClickLine);
    }

    [Fact]
    public void MarketGroupsPaksByModAndFileAndFindsPlanClashes()
    {
        CatalogEntry E(int mod, int file, string pak, string asset) => new() { ModId = mod, FileId = file, ModName = $"M{mod}", FileName = $"f{file}.zip", Pak = pak, Assets = { $"RED/Content/Chara/{asset}.uasset" } };
        var board = new CharacterBoard(Array.Empty<Mod>(), _ => ModFootprint.Empty, new[]
        {
            E(1, 10, "a.pak", "MAY/Costume01/Material/Color06/x"),
            E(1, 10, "b.pak", "MAY/Costume01/Mesh/may_body"),
            E(1, 11, "c.pak", "MAY/Costume01/Material/Color11/x"),
            E(2, 20, "d.pak", "MAY/Costume01/Mesh/may_body"),
            E(3, 30, "e.pak", "SOL/Costume01/Material/Color01/x"),
        });

        var may = board.MarketFor("MAY");

        Assert.Equal(new[] { "M1", "M2" }, may.Select(m => m.Name));
        var m1 = may[0];
        Assert.Equal(2, m1.Files.Count);
        Assert.Equal(2, m1.Files[0].Paks.Count);
        Assert.Equal(new[] { new SlotKey("MAY", SlotKind.Color, 6), new SlotKey("MAY", SlotKind.Color, 11), new SlotKey("MAY", SlotKind.Body) }, m1.CellsOf("MAY"));
        var clashes = CharacterBoard.PlanClashes(new[] { m1.Files[0], m1.Files[1], may[1].Files[0] });
        Assert.Single(clashes);
        Assert.Equal((10, 20), (clashes[0].A.FileId, clashes[0].B.FileId));
    }
}

public class CatalogLoadTests
{
    [Fact]
    public void LoadSharesPathsKeepsFootprintsAndUnionsFiles()
    {
        var path = System.IO.Path.GetTempFileName();
        try
        {
            const string color = "RED/Content/Chara/MAY/Costume01/Material/Color03/MAY_base.uasset";
            const string body = "RED/Content/Chara/MAY/Costume01/Mesh/may_body.uasset";
            System.IO.File.WriteAllText(path, "[" +
                $"{{\"mod_id\":1,\"file_id\":10,\"pak\":\"a.pak\",\"assets\":[\"{color}\"]}}," +
                $"{{\"mod_id\":1,\"file_id\":10,\"pak\":\"b.pak\",\"assets\":[\"{body}\"]}}," +
                $"{{\"mod_id\":2,\"file_id\":20,\"pak\":\"c.pak\",\"assets\":[\"{color}\",\"RED/Content/ShaderArchive-Global-PCD3D_SM5.ushaderbytecode\"]}}]");

            var entries = CatalogEntry.Load(path);

            Assert.All(entries, e => Assert.Null(e.Assets));
            Assert.Same(entries[0].Footprint.Assets.Single(), entries[2].Footprint.Assets.Single());
            var board = new CharacterBoard(new List<Mod>(), _ => ModFootprint.Empty, entries, _ => null);
            var file = board.MarketFiles.Single(f => f.FileId == 10);
            Assert.Equal(2, file.Footprint.Assets.Count);
            Assert.Contains(new SlotKey("MAY", SlotKind.Body, 0), file.Footprint.Cells);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }
}
