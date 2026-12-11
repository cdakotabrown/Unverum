using System.Net;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Unverum;
using Xunit;

[CollectionDefinition("ImageCache", DisableParallelization = true)]
public class ImageCacheCollection { }

/// <summary>ImageCache against a local HttpListener serving a generated PNG.</summary>
[Collection("ImageCache")]
public class ImageCacheTests : IDisposable
{
    private readonly HttpListener listener;
    private readonly string baseUrl;
    private readonly string disk = Path.Combine(Path.GetTempPath(), $"unverum-img-{Guid.NewGuid():N}");
    private readonly string oldDisk = ImageCache.DiskFolder;
    private readonly byte[] png = MakePng(400, 200);
    private int hits;

    public ImageCacheTests()
    {
        ImageCache.DiskFolder = disk;
        ImageCache.ClearMemory();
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
                Interlocked.Increment(ref hits);
                await Task.Delay(100); // long enough for concurrent requests to overlap
                var found = ctx.Request.Url.AbsolutePath.EndsWith(".png");
                ctx.Response.StatusCode = found ? 200 : 404;
                var body = found ? png : new byte[0];
                ctx.Response.ContentLength64 = body.Length;
                ctx.Response.OutputStream.Write(body);
                ctx.Response.Close();
            }
        });
    }

    public void Dispose()
    {
        listener.Close();
        ImageCache.ClearMemory();
        ImageCache.DiskFolder = oldDisk;
        if (Directory.Exists(disk))
            Directory.Delete(disk, true);
    }

    private static byte[] MakePng(int w, int h)
    {
        var pixels = new byte[w * h * 4];
        Array.Fill(pixels, (byte)200);
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    [Fact]
    public async Task ConcurrentRequestsShareOneDownload()
    {
        var uri = new Uri(baseUrl + "a.png");
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => ImageCache.GetAsync(uri)));
        Assert.Equal(1, hits);
        Assert.All(results, r => Assert.Same(results[0], r));
        Assert.True(results[0].IsFrozen);
        Assert.Equal(400, results[0].PixelWidth);
    }

    [Fact]
    public async Task DecodesThumbnailsSmall()
    {
        var image = await ImageCache.GetAsync(new Uri(baseUrl + "b.png"), decodeHeight: 50);
        Assert.Equal(50, image.PixelHeight);
        Assert.Equal(100, image.PixelWidth); // aspect ratio kept
    }

    [Fact]
    public async Task SecondSessionReadsFromDisk()
    {
        var uri = new Uri(baseUrl + "c.png");
        await ImageCache.GetAsync(uri);
        ImageCache.ClearMemory(); // like restarting the app
        var again = await ImageCache.GetAsync(uri);
        Assert.NotNull(again);
        Assert.Equal(1, hits);
        Assert.True(File.Exists(ImageCache.DiskPath(uri)));
    }

    [Fact]
    public async Task MissingAndRelativeImagesAreNull()
    {
        Assert.Null(await ImageCache.GetAsync(new Uri(baseUrl + "missing.jpg")));
        Assert.Null(await ImageCache.GetAsync(new Uri("", UriKind.Relative)));
        Assert.Null(await ImageCache.GetAsync(null));
        Assert.False(File.Exists(ImageCache.DiskPath(new Uri(baseUrl + "missing.jpg"))));
    }

    [Fact]
    public async Task MemoryStaysWithinBudget()
    {
        var old = ImageCache.MemoryBudgetBytes;
        try
        {
            ImageCache.MemoryBudgetBytes = 400 * 200 * 4 * 2; // room for two
            for (int i = 0; i < 5; i++)
                await ImageCache.GetAsync(new Uri($"{baseUrl}m{i}.png"));
            Assert.True(ImageCache.MemoryUsed <= ImageCache.MemoryBudgetBytes);
        }
        finally
        {
            ImageCache.MemoryBudgetBytes = old;
        }
    }

    [Fact]
    public void TrimDiskKeepsNewestWithinBudget()
    {
        Directory.CreateDirectory(disk);
        for (int i = 0; i < 5; i++)
        {
            var f = Path.Combine(disk, $"{i}.img");
            File.WriteAllBytes(f, new byte[1000]);
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(i));
            File.SetLastAccessTimeUtc(f, DateTime.UtcNow.AddMinutes(i));
        }
        var old = ImageCache.DiskBudgetBytes;
        try
        {
            ImageCache.DiskBudgetBytes = 2500;
            ImageCache.TrimDisk();
        }
        finally
        {
            ImageCache.DiskBudgetBytes = old;
        }
        Assert.Equal(new[] { "3.img", "4.img" }, Directory.GetFiles(disk).Select(Path.GetFileName).OrderBy(x => x));
    }
}

public class ModFilesTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"unverum-link-{Guid.NewGuid():N}");
    public ModFilesTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    private string Source(string content = "pak data")
    {
        var path = Path.Combine(root, "Mods", "M", "a.pak");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void LinksOnTheSameDrive()
    {
        var src = Source();
        var dst = Path.Combine(root, "~mods", "~a", "M", "a_9_P.pak");
        Assert.Equal(PlaceResult.Linked, ModFiles.Place(src, dst));
        Assert.Equal("pak data", File.ReadAllText(dst));
        Assert.Equal(2, ModFiles.LinkCount(src));
    }

    [Fact]
    public void PlacingAgainOverItsOwnLinkKeepsTheSource()
    {
        var src = Source();
        var dst = Path.Combine(root, "~mods", "a_9_P.pak");
        ModFiles.Place(src, dst);
        ModFiles.Place(src, dst); // a naive File.Copy here would truncate src
        Assert.Equal("pak data", File.ReadAllText(src));
        Assert.Equal("pak data", File.ReadAllText(dst));
    }

    [Fact]
    public void WipingTheGameFolderLeavesTheModAlone()
    {
        var src = Source();
        ModFiles.Place(src, Path.Combine(root, "~mods", "a_9_P.pak"));
        Directory.Delete(Path.Combine(root, "~mods"), true);
        Assert.Equal("pak data", File.ReadAllText(src));
        Assert.Equal(1, ModFiles.LinkCount(src));
    }

    [Fact]
    public void ReplacesAnOrdinaryFileAndCanBeForcedToCopy()
    {
        var src = Source("new");
        var dst = Path.Combine(root, "~mods", "a_9_P.pak");
        Directory.CreateDirectory(Path.GetDirectoryName(dst));
        File.WriteAllText(dst, "old");
        ModFiles.AllowLinks = false;
        try
        {
            Assert.Equal(PlaceResult.Copied, ModFiles.Place(src, dst));
        }
        finally
        {
            ModFiles.AllowLinks = true;
        }
        Assert.Equal("new", File.ReadAllText(dst));
        Assert.Equal(1, ModFiles.LinkCount(src));
    }
}
