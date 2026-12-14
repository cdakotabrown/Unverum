using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Unverum
{
    public enum CatalogRefreshOutcome { Updated, AlreadyCurrent, NotPublished, Failed }

    public sealed record CatalogRefreshResult(CatalogRefreshOutcome Outcome, int Entries = 0, Exception Error = null);

    /// <summary>
    /// Where the Characters tab gets its GameBanana catalogue: the published one (a "catalog" pre-release
    /// on this fork's GitHub, kept current by .github/workflows/catalog.yml), or a local one written by
    /// Tools/gbcache/export.py, whichever is newer.
    /// </summary>
    public static class CatalogStore
    {
        // A pre-release, so the self-updater's releases/latest never picks it
        public const string PublishedUrl = "https://github.com/cdakotabrown/Unverum/releases/download/catalog/catalog-strive.json.gz";

        public static string LocalPath => Path.Combine(Global.assemblyLocation, "Tools", "gbcache", "catalog.json");
        public static string DownloadedPath => Path.Combine(Global.assemblyLocation, "Catalog", "catalog-strive.json");
        private static string ETagPath => DownloadedPath + ".etag";

        /// <summary>The catalogue file to read, or null if there is none yet.</summary>
        public static string ActivePath => Newest(LocalPath, DownloadedPath);

        internal static string Newest(string a, string b)
        {
            var hasA = File.Exists(a);
            var hasB = File.Exists(b);
            if (hasA && hasB)
                return File.GetLastWriteTimeUtc(a) >= File.GetLastWriteTimeUtc(b) ? a : b;
            return hasA ? a : hasB ? b : null;
        }

        public static DateTime? DownloadedAt => File.Exists(DownloadedPath) ? File.GetLastWriteTime(DownloadedPath) : null;

        /// <summary>Downloads the published catalogue if it changed since the last download (ETag).</summary>
        public static async Task<CatalogRefreshResult> RefreshAsync(CancellationToken cancellationToken = default) =>
            await RefreshAsync(PublishedUrl, DownloadedPath, Net.Client, cancellationToken);

        internal static async Task<CatalogRefreshResult> RefreshAsync(string url, string destination, HttpClient client, CancellationToken cancellationToken)
        {
            var etagPath = destination + ".etag";
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (File.Exists(destination) && File.Exists(etagPath)
                    && EntityTagHeaderValue.TryParse(File.ReadAllText(etagPath).Trim(), out var etag))
                    request.Headers.IfNoneMatch.Add(etag);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode == HttpStatusCode.NotModified)
                    return new CatalogRefreshResult(CatalogRefreshOutcome.AlreadyCurrent);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return new CatalogRefreshResult(CatalogRefreshOutcome.NotPublished);
                response.EnsureSuccessStatusCode();

                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                var temp = destination + ".download";
                await using (var body = await response.Content.ReadAsStreamAsync(timeout.Token))
                await using (var gunzip = new GZipStream(body, CompressionMode.Decompress))
                await using (var file = File.Create(temp))
                    await gunzip.CopyToAsync(file, timeout.Token);

                // Only replace the current catalogue with one that parses
                int entries;
                try
                {
                    entries = CatalogEntry.Load(temp).Count;
                }
                catch (JsonException)
                {
                    File.Delete(temp);
                    throw;
                }
                File.Move(temp, destination, true);
                if (response.Headers.ETag != null)
                    File.WriteAllText(etagPath, response.Headers.ETag.ToString());
                else if (File.Exists(etagPath))
                    File.Delete(etagPath);
                return new CatalogRefreshResult(CatalogRefreshOutcome.Updated, entries);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                return new CatalogRefreshResult(CatalogRefreshOutcome.Failed, Error: e);
            }
        }
    }
}
