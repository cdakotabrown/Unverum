using System.Collections.ObjectModel;
using System.Threading;
using Unverum;
using Xunit;

public class ModScannerTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"unverum-scan-{Guid.NewGuid():N}");

    public ModScannerTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    private string Pak(string mod, string relative, int size = 10)
    {
        var path = Path.Combine(root, mod, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    [Fact]
    public void CountsEveryFileOnceIncludingLooseRootFiles()
    {
        Pak("A", "x.pak", 100);
        Pak("A", Path.Combine("sub", "y.txt"), 5);
        Pak("B", "z.PAK", 7);
        File.WriteAllBytes(Path.Combine(root, "loose.zip"), new byte[3]);

        var scan = ModScanner.Scan(root);

        Assert.Equal(4, scan.FileCount);
        Assert.Equal(115, scan.Bytes);
        Assert.Single(scan.Mods["A"].Paks);
        Assert.Single(scan.Mods["B"].Paks); // extension match ignores case
        Assert.False(scan.Contains("loose.zip"));
    }

    [Fact]
    public void MissingFolderIsEmpty()
    {
        var scan = ModScanner.Scan(Path.Combine(root, "nope"));
        Assert.Empty(scan.Mods);
        Assert.Equal(0, scan.FileCount);
    }

    [Fact]
    public void AddsNewModsDisabledAndRemovesDeletedOnes()
    {
        Pak("Keep", "a.pak");
        Pak("New", "b.pak");
        var list = new ObservableCollection<Mod>
        {
            new() { name = "Keep", enabled = true },
            new() { name = "Gone", enabled = true },
        };

        var (added, removed) = ModScanner.Apply(ModScanner.Scan(root), list);

        Assert.Equal(new[] { "New" }, added);
        Assert.Equal(new[] { "Gone" }, removed);
        Assert.Equal(new[] { "Keep", "New" }, list.Select(m => m.name));
        Assert.True(list[0].enabled);   // existing choice kept
        Assert.False(list[1].enabled);  // new mods start off
    }

    [Fact]
    public void KeepsLoadOrderOfExistingMods()
    {
        foreach (var name in new[] { "A", "B", "C" })
            Pak(name, "m.pak");
        var list = new ObservableCollection<Mod> { new() { name = "C" }, new() { name = "A" }, new() { name = "B" } };

        ModScanner.Apply(ModScanner.Scan(root), list);

        Assert.Equal(new[] { "C", "A", "B" }, list.Select(m => m.name));
    }

    [Fact]
    public void SyncsPaksAndKeepsDisabledChoices()
    {
        var kept = Pak("M", "kept.pak");
        var added = Pak("M", Path.Combine("deep", "new.pak"));
        var mod = new Mod { name = "M", paks = new() { [kept] = false, [Path.Combine(root, "M", "deleted.pak")] = true } };

        ModScanner.Apply(ModScanner.Scan(root), new List<Mod> { mod });

        Assert.Equal(2, mod.paks.Count);
        Assert.False(mod.paks[kept]);  // user turned it off; stays off
        Assert.True(mod.paks[added]);  // new paks start on
    }

    [Fact]
    public void PartialReadDoesNotDropPakChoices()
    {
        var pak = Path.Combine(root, "M", "a.pak");
        var mod = new Mod { name = "M", paks = new() { [pak] = false } };
        var scan = new ModScan(new[] { new ModFolder("M", Array.Empty<string>(), 0, 0, Complete: false) }, 0, 0);

        ModScanner.Apply(scan, new List<Mod> { mod });

        Assert.False(mod.paks[pak]);
    }
}

public class DebouncedActionTests
{
    [Fact]
    public async Task CoalescesABurstIntoOneRun()
    {
        int runs = 0;
        using var d = new DebouncedAction(() => Interlocked.Increment(ref runs), TimeSpan.FromMilliseconds(50));
        for (int i = 0; i < 100; i++)
            d.Request();
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.Equal(1, runs);
        Assert.False(d.IsPending);
    }

    [Fact]
    public void FlushRunsPendingWorkImmediatelyOnce()
    {
        int runs = 0, flushes = 0;
        using var d = new DebouncedAction(() => runs++, TimeSpan.FromMinutes(5), () => flushes++);
        d.Flush();                 // nothing pending: no-op
        Assert.Equal(0, flushes);
        d.Request();
        d.Flush();
        d.Flush();
        Assert.Equal(1, flushes);
        Assert.Equal(0, runs);
    }
}
