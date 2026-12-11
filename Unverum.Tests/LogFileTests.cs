using Unverum;
using Xunit;

public class LogFileTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), $"unverum-logs-{Guid.NewGuid():N}");
    public void Dispose() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    [Fact]
    public void WritesEveryLineImmediately()
    {
        var logger = new Logger(null, dir);
        logger.WriteLine("Checking 420 mods for updates...", LoggerType.Info);
        logger.WriteLine("Download stalled", LoggerType.Warning);
        // readable while still open (e.g. while Unverum is running)
        using var read = new FileStream(logger.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var text = new StreamReader(read).ReadToEnd();
        Assert.Contains("[INFO] Checking 420 mods for updates...", text);
        Assert.Contains("[WARNING] Download stalled", text);
    }

    [Fact]
    public void KeepsOnlyTheMostRecentSessions()
    {
        Directory.CreateDirectory(dir);
        for (int i = 0; i < 15; i++)
        {
            var f = Path.Combine(dir, $"Unverum-old{i:00}.log");
            File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-30 + i));
        }
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "not a log");
        var log = LogFile.TryOpen(dir);
        var logs = Directory.GetFiles(dir, "Unverum-*.log").Select(Path.GetFileName).ToList();
        Assert.Equal(LogFile.Keep, logs.Count);
        Assert.Contains(Path.GetFileName(log.Path), logs);
        Assert.Contains("Unverum-old14.log", logs);
        Assert.DoesNotContain("Unverum-old00.log", logs);
        Assert.True(File.Exists(Path.Combine(dir, "notes.txt")));
    }

    [Fact]
    public void UnwritableFolderMeansNoFileNotACrash()
    {
        var blocker = Path.Combine(Path.GetTempPath(), $"unverum-blocker-{Guid.NewGuid():N}");
        File.WriteAllText(blocker, "a file where the folder should be");
        try
        {
            var logger = new Logger(null, blocker);
            Assert.Null(logger.FilePath);
            logger.WriteLine("still fine", LoggerType.Info);
        }
        finally
        {
            File.Delete(blocker);
        }
    }
}
