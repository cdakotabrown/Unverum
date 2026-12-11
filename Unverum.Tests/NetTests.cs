using System.Net;
using System.Text;
using Unverum;

namespace Unverum.Tests
{
    /// <summary>Net behaviour against a local HttpListener, so these run offline and deterministically.</summary>
    public class NetTests : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly string baseUrl;
        private int hits;

        public NetTests()
        {
            var port = Random.Shared.Next(40000, 60000);
            baseUrl = $"http://localhost:{port}/";
            listener.Prefixes.Add(baseUrl);
            listener.Start();
        }

        public void Dispose() => listener.Close();

        private void Serve(Func<int, (int Status, string Body)> respond)
        {
            _ = Task.Run(async () =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync(); } catch { return; }
                    var (status, body) = respond(Interlocked.Increment(ref hits));
                    ctx.Response.StatusCode = status;
                    var bytes = Encoding.UTF8.GetBytes(body);
                    ctx.Response.ContentLength64 = bytes.Length;
                    ctx.Response.OutputStream.Write(bytes);
                    ctx.Response.Close();
                }
            });
        }

        [Fact]
        public async Task RetriesTransientErrorsThenSucceeds()
        {
            Serve(n => n < 3 ? (504, "gateway timeout") : (200, "ok"));
            var body = await Net.GetStringAsync(baseUrl + "x", TestContext.Current.CancellationToken);
            Assert.Equal("ok", body);
            Assert.Equal(3, hits);
        }

        [Fact]
        public async Task DoesNotRetryClientErrors()
        {
            Serve(_ => (400, "{\"_sErrorCode\":\"NO_SUCH_RECORD\"}"));
            var e = await Assert.ThrowsAsync<HttpStatusException>(() => Net.GetStringAsync(baseUrl + "x", TestContext.Current.CancellationToken));
            Assert.Equal(HttpStatusCode.BadRequest, e.StatusCode);
            Assert.Contains("NO_SUCH_RECORD", e.Body);
            Assert.Equal(1, hits);
        }

        [Fact]
        public async Task GivesUpAfterMaxAttempts()
        {
            Serve(_ => (503, "down"));
            await Assert.ThrowsAsync<HttpStatusException>(() => Net.GetStringAsync(baseUrl + "x", TestContext.Current.CancellationToken, attempts: 2));
            Assert.Equal(2, hits);
        }

        [Fact]
        public async Task FailedDownloadLeavesNoFile()
        {
            Serve(_ => (404, "<html>not found</html>"));
            var dest = Path.Combine(Path.GetTempPath(), $"unverum-test-{Guid.NewGuid():N}.zip");
            await Assert.ThrowsAsync<HttpStatusException>(() => Net.DownloadFileAsync(baseUrl + "file.zip", dest, "file.zip", cancellationToken: TestContext.Current.CancellationToken));
            Assert.False(File.Exists(dest));
        }

        [Fact]
        public async Task DownloadWritesExactBytes()
        {
            var payload = new string('x', 200_000);
            Serve(_ => (200, payload));
            var dest = Path.Combine(Path.GetTempPath(), $"unverum-test-{Guid.NewGuid():N}.bin");
            try
            {
                await Net.DownloadFileAsync(baseUrl + "file.bin", dest, "file.bin", cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(payload.Length, new FileInfo(dest).Length);
            }
            finally
            {
                File.Delete(dest);
            }
        }

        [Theory]
        [InlineData("{\"_aErrorData\":{\"_csvRowIds\":{\"_sErrorCode\":\"NO_SUCH_RECORD\",\"_sErrorMessage\":\"Record Mod.123 doesn't exist\"}}}", true, 123)]
        [InlineData("{\"_sErrorCode\":\"SOMETHING_ELSE\"}", false, 0)]
        [InlineData(null, false, 0)]
        public void ParsesMissingRecordErrors(string body, bool expected, int expectedId)
        {
            Assert.Equal(expected, ModUpdater.TryGetMissingRecord(body, "Mod", out var id));
            Assert.Equal(expectedId, id);
        }
    }
}
