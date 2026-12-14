using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using Unverum;
using Xunit;

public class CatalogStoreTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"unverum-catalog-{Guid.NewGuid():N}");
    private string Destination => Path.Combine(root, "Catalog", "catalog-strive.json");

    public CatalogStoreTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    private sealed class FakeHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond;
        public HttpRequestMessage Last;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            return Task.FromResult(Respond(request));
        }
    }

    private static HttpResponseMessage Gzipped(string json, string etag)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, true))
            gz.Write(Encoding.UTF8.GetBytes(json));
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ms.ToArray()) };
        if (etag != null)
            response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    }

    private const string OneEntry = "[{\"mod_id\":1,\"file_id\":2,\"mod\":\"A\",\"file\":\"a.zip\",\"pak\":\"a.pak\",\"assets\":[]}]";

    [Fact]
    public async Task DownloadsThenUsesETagAndKeepsOldCopyOnBadData()
    {
        var handler = new FakeHandler { Respond = _ => Gzipped(OneEntry, "\"v1\"") };
        var client = new HttpClient(handler);

        var first = await CatalogStore.RefreshAsync("https://example.test/c.json.gz", Destination, client, CancellationToken.None);
        Assert.Equal(CatalogRefreshOutcome.Updated, first.Outcome);
        Assert.Equal(1, first.Entries);
        Assert.Single(CatalogEntry.Load(Destination));

        handler.Respond = req => new HttpResponseMessage(req.Headers.IfNoneMatch.Any(t => t.Tag == "\"v1\"") ? HttpStatusCode.NotModified : HttpStatusCode.OK);
        var second = await CatalogStore.RefreshAsync("https://example.test/c.json.gz", Destination, client, CancellationToken.None);
        Assert.Equal(CatalogRefreshOutcome.AlreadyCurrent, second.Outcome);

        File.Delete(Destination + ".etag");
        handler.Respond = _ => Gzipped("not json", "\"v2\"");
        var third = await CatalogStore.RefreshAsync("https://example.test/c.json.gz", Destination, client, CancellationToken.None);
        Assert.Equal(CatalogRefreshOutcome.Failed, third.Outcome);
        Assert.Single(CatalogEntry.Load(Destination)); // old catalogue kept
        Assert.False(File.Exists(Destination + ".download"));
    }

    [Fact]
    public async Task MissingReleaseIsNotPublished()
    {
        var client = new HttpClient(new FakeHandler { Respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound) });

        var result = await CatalogStore.RefreshAsync("https://example.test/c.json.gz", Destination, client, CancellationToken.None);

        Assert.Equal(CatalogRefreshOutcome.NotPublished, result.Outcome);
    }

    [Fact]
    public void NewestOfLocalAndDownloadedWins()
    {
        var a = Path.Combine(root, "a.json");
        var b = Path.Combine(root, "b.json");
        Assert.Null(CatalogStore.Newest(a, b));
        File.WriteAllText(a, "[]");
        Assert.Equal(a, CatalogStore.Newest(a, b));
        File.WriteAllText(b, "[]");
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddDays(-1));
        Assert.Equal(b, CatalogStore.Newest(a, b));
    }
}
