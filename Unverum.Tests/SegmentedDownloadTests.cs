using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using Unverum;
using Xunit;

[CollectionDefinition("Segmented", DisableParallelization = true)]
public class SegmentedCollection { }

/// <summary>Parallel ranged downloads against a local server that serves (or refuses) byte ranges.</summary>
[Collection("Segmented")]
public class SegmentedDownloadTests : IDisposable
{
    private readonly HttpListener listener;
    private readonly string baseUrl;
    private readonly byte[] payload = new byte[3 * 1024 * 1024 + 12345];
    private readonly string dir = Path.Combine(Path.GetTempPath(), $"unverum-seg-{Guid.NewGuid():N}");
    private readonly ConcurrentQueue<string> rangesSeen = new();
    private readonly ConcurrentDictionary<long, int> failuresLeft = new();
    private readonly ConcurrentDictionary<long, int> cutsLeft = new();   // send half the piece, then drop the connection
    private readonly ConcurrentDictionary<long, int> stallsLeft = new(); // send half, then go silent
    private int concurrent, maxConcurrent;
    private bool honourRanges = true;

    public SegmentedDownloadTests()
    {
        new Random(7).NextBytes(payload);
        Directory.CreateDirectory(dir);
        Net.SegmentedThreshold = 1024 * 1024;
        Net.ChunkSize = 256 * 1024;
        for (int attempt = 0; ; attempt++)
        {
            var url = $"http://localhost:{Random.Shared.Next(40000, 60000)}/";
            listener = new HttpListener();
            listener.Prefixes.Add(url);
            try { listener.Start(); baseUrl = url; break; }
            catch (HttpListenerException) when (attempt < 20) { listener.Close(); }
        }
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); } catch { return; }
                _ = Task.Run(() => Handle(ctx));
            }
        });
    }

    private async Task Handle(HttpListenerContext ctx)
    {
        var now = Interlocked.Increment(ref concurrent);
        InterlockedMax(ref maxConcurrent, now);
        try
        {
            var res = ctx.Response;
            res.Headers["Accept-Ranges"] = "bytes";
            var range = ctx.Request.Headers["Range"];
            var m = range == null ? null : Regex.Match(range, @"bytes=(\d+)-(\d+)");
            if (m == null || !honourRanges)
            {
                res.StatusCode = 200;
                res.ContentLength64 = payload.Length;
                await res.OutputStream.WriteAsync(payload);
                res.Close();
                return;
            }
            long start = long.Parse(m.Groups[1].Value), end = long.Parse(m.Groups[2].Value);
            rangesSeen.Enqueue(range);
            await Task.Delay(30); // let pieces overlap
            if (failuresLeft.TryGetValue(start, out var left) && left > 0)
            {
                failuresLeft[start] = left - 1;
                res.StatusCode = 503;
                res.Close();
                return;
            }
            res.StatusCode = 206;
            res.Headers["Content-Range"] = $"bytes {start}-{end}/{payload.Length}";
            res.ContentLength64 = end - start + 1;
            var half = (int)(end - start + 1) / 2;
            if (cutsLeft.TryGetValue(start, out var cuts) && cuts > 0)
            {
                cutsLeft[start] = cuts - 1;
                await res.OutputStream.WriteAsync(payload.AsMemory((int)start, half));
                await res.OutputStream.FlushAsync();
                await Task.Delay(100);
                res.Abort();
                return;
            }
            if (stallsLeft.TryGetValue(start, out var stalls) && stalls > 0)
            {
                stallsLeft[start] = stalls - 1;
                await res.OutputStream.WriteAsync(payload.AsMemory((int)start, half));
                await res.OutputStream.FlushAsync();
                await Task.Delay(3000);
                res.Abort();
                return;
            }
            await res.OutputStream.WriteAsync(payload.AsMemory((int)start, (int)(end - start + 1)));
            res.Close();
        }
        catch { }
        finally { Interlocked.Decrement(ref concurrent); }
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
    }

    public void Dispose()
    {
        listener.Close();
        Net.SegmentedThreshold = 8L * 1024 * 1024;
        Net.ChunkSize = 4 * 1024 * 1024;
        Net.PieceStallTimeout = TimeSpan.FromSeconds(20);
        Net.PieceAttempts = 8;
        Directory.Delete(dir, true);
    }

    private string Target => Path.Combine(dir, "mod.rar");

    [Fact]
    public async Task DownloadsInParallelPiecesAndReassemblesExactly()
    {
        var reports = new ConcurrentQueue<DownloadProgress>();
        await Net.DownloadFileAsync(baseUrl + "f.rar", Target, "mod.rar",
            new SyncProgress(reports.Enqueue), TestContext.Current.CancellationToken);
        Assert.Equal(payload, File.ReadAllBytes(Target));
        Assert.Equal(13, rangesSeen.Count); // 3 MB + a bit in 256 KB pieces
        Assert.True(maxConcurrent > 1, "pieces should download at the same time");
        Assert.True(maxConcurrent <= 4 + 1); // 4 range connections (+ the initial request)
        Assert.Equal(1f, reports.Last().Percentage);
    }

    [Fact]
    public async Task RetriesFailedPiecesOnTheirOwn()
    {
        failuresLeft[0] = 2;
        failuresLeft[256 * 1024 * 5] = 1;
        await Net.DownloadFileAsync(baseUrl + "f.rar", Target, "mod.rar", null, TestContext.Current.CancellationToken);
        Assert.Equal(payload, File.ReadAllBytes(Target));
        Assert.Equal(13 + 3, rangesSeen.Count); // only the failed pieces were fetched again
    }

    [Fact]
    public async Task FallsBackWhenTheServerIgnoresRanges()
    {
        honourRanges = false;
        await Net.DownloadFileAsync(baseUrl + "f.rar", Target, "mod.rar", null, TestContext.Current.CancellationToken);
        Assert.Equal(payload, File.ReadAllBytes(Target));
    }

    [Fact]
    public async Task SmallFilesUseOneConnection()
    {
        Net.SegmentedThreshold = payload.Length + 1;
        await Net.DownloadFileAsync(baseUrl + "f.rar", Target, "mod.rar", null, TestContext.Current.CancellationToken);
        Assert.Equal(payload, File.ReadAllBytes(Target));
        Assert.Empty(rangesSeen);
    }

    [Fact]
    public async Task PieceThatNeverSucceedsFailsTheDownloadAndRemovesTheFile()
    {
        failuresLeft[256 * 1024 * 3] = 1000;
        await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            Net.DownloadFileAsync(baseUrl + "f.rar", Target, "mod.rar", null, TestContext.Current.CancellationToken, attempts: 1));
        Assert.False(File.Exists(Target));
    }

    private const int Piece = 256 * 1024;

    [Fact]
    public async Task CutConnectionResumesFromTheByteItReached()
    {
        cutsLeft[Piece * 2] = 1;
        await Net.DownloadFileAsync(baseUrl + "f.rar", Target, "mod.rar", null, TestContext.Current.CancellationToken);
        Assert.Equal(payload, File.ReadAllBytes(Target));
        // the retry asked for the rest of the piece, not the whole piece again
        Assert.Contains(rangesSeen, r => r.StartsWith($"bytes={Piece * 2 + Piece / 2}-"));
    }

    [Fact]
    public async Task StalledPieceIsRetriedQuickly()
    {
        Net.PieceStallTimeout = TimeSpan.FromMilliseconds(800);
        stallsLeft[Piece * 4] = 1;
        await Net.DownloadFileAsync(baseUrl + "f.rar", Target, "mod.rar", null, TestContext.Current.CancellationToken);
        Assert.Equal(payload, File.ReadAllBytes(Target));
        Assert.Contains(rangesSeen, r => r.StartsWith($"bytes={Piece * 4 + Piece / 2}-"));
    }

    [Fact]
    public async Task WholeDownloadRetryKeepsFinishedPieces()
    {
        Net.PieceAttempts = 2;
        failuresLeft[Piece * 7] = 2; // exhausts the piece's attempts once, fails the first whole attempt
        await Net.DownloadFileAsync(baseUrl + "f.rar", Target, "mod.rar", null, TestContext.Current.CancellationToken);
        Assert.Equal(payload, File.ReadAllBytes(Target));
        // first attempt: every piece once + piece 7 twice (both 503). Second attempt: only piece 7.
        Assert.Equal(13 + 1 + 1, rangesSeen.Count);
    }

    private sealed class SyncProgress(Action<DownloadProgress> onReport) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => onReport(value);
    }
}

public class TransferRateTests
{
    [Fact]
    public void ReportsSpeedAndTimeLeft()
    {
        var rate = new TransferRate();
        var t = DateTime.UtcNow;
        Assert.Equal("", rate.Describe(100));
        rate.Add(t, 0);
        rate.Add(t.AddSeconds(2), 2 * 1024 * 1024);
        Assert.Equal(1024 * 1024, rate.BytesPerSecond.Value, 1);
        Assert.Equal(" • 1.0 MB/s • 1m 30s left", rate.Describe(90L * 1024 * 1024));
    }

    [Fact]
    public void SaysWaitingWhenNothingArrives()
    {
        var rate = new TransferRate();
        var t = DateTime.UtcNow;
        rate.Add(t, 500);
        rate.Add(t.AddSeconds(3), 500);
        Assert.Equal(" • waiting for server...", rate.Describe(1000));
    }
}
