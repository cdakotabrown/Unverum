using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Unverum
{
    /// <summary>
    /// A non-success HTTP response. Carries the status code and response body so
    /// callers can inspect API error payloads (e.g. GameBanana's NO_SUCH_RECORD).
    /// </summary>
    public class HttpStatusException : HttpRequestException
    {
        public string Body { get; }
        public string Url { get; }
        public HttpStatusException(HttpStatusCode status, string reason, string body, string url)
            : base($"{(int)status} {reason}", null, status)
        {
            Body = body;
            Url = url;
        }
    }

    /// <summary>
    /// Shared networking for all of Unverum: one pooled HttpClient, per-request
    /// timeouts, and retries with exponential backoff for transient failures
    /// (network errors, timeouts, 408, 429 and 5xx).
    /// </summary>
    public static class Net
    {
        public static readonly HttpClient Client = CreateClient();

        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan DownloadStallTimeout = TimeSpan.FromSeconds(60);
        // GameBanana's file servers throttle each connection (often 100-300 KB/s) but serve byte ranges,
        // so big files are fetched as small pieces over several connections at once.
        internal static int DownloadConnections { get; set; } = 4;
        internal static long SegmentedThreshold { get; set; } = 8L * 1024 * 1024;
        internal static int ChunkSize { get; set; } = 4 * 1024 * 1024;
        // A piece that goes quiet this long is retried on a fresh connection, carrying on from where it stopped
        internal static TimeSpan PieceStallTimeout { get; set; } = TimeSpan.FromSeconds(20);
        internal static int PieceAttempts { get; set; } = 8;
        private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);
        private const int DefaultAttempts = 4;

        private static HttpClient CreateClient()
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(15),
                // Recycle connections so DNS changes on GameBanana's side are picked up
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                MaxConnectionsPerServer = 8,
            };
            // Timeouts are applied per request (see SendAsync) so long downloads aren't cut off
            var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"Unverum/{version}");
            return client;
        }

        public static bool IsTransient(HttpStatusCode code) =>
            code == HttpStatusCode.RequestTimeout
            || code == HttpStatusCode.TooManyRequests
            || ((int)code >= 500 && code != HttpStatusCode.NotImplemented);

        /// <summary>
        /// GET a URL, retrying transient failures. Returns a successful response whose
        /// content is fully buffered (or only headers, for ResponseHeadersRead). The
        /// caller disposes it. Throws HttpStatusException for non-success responses,
        /// TimeoutException when the server doesn't answer in time.
        /// </summary>
        public static async Task<HttpResponseMessage> GetAsync(string url,
            HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead,
            CancellationToken cancellationToken = default, TimeSpan? timeout = null, int attempts = DefaultAttempts)
        {
            var perAttemptTimeout = timeout ?? DefaultTimeout;
            for (int attempt = 1; ; attempt++)
            {
                Exception failure;
                TimeSpan? retryAfter = null;
                using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    timeoutCts.CancelAfter(perAttemptTimeout);
                    HttpResponseMessage response = null;
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get, url);
                        response = await Client.SendAsync(request, completion, timeoutCts.Token);
                        if (response.IsSuccessStatusCode)
                            return response;
                        var body = await TryReadBody(response, timeoutCts.Token);
                        var error = new HttpStatusException(response.StatusCode, response.ReasonPhrase, body, url);
                        retryAfter = GetRetryAfter(response);
                        response.Dispose();
                        if (!IsTransient(error.StatusCode.Value))
                            throw error;
                        failure = error;
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        response?.Dispose();
                        failure = new TimeoutException($"{HostOf(url)} didn't respond within {perAttemptTimeout.TotalSeconds:0}s");
                    }
                    catch (HttpRequestException e) when (e is not HttpStatusException)
                    {
                        // Connection-level failure (DNS, refused, reset...)
                        response?.Dispose();
                        failure = e;
                    }
                    catch (IOException e)
                    {
                        response?.Dispose();
                        failure = e;
                    }
                }
                if (attempt >= attempts)
                    throw failure;
                var delay = Backoff(attempt, retryAfter);
                Global.logger?.WriteLine($"Request to {HostOf(url)} failed ({Describe(failure)}), retrying in {delay.TotalSeconds:0.#}s " +
                    $"(attempt {attempt + 1}/{attempts})...", LoggerType.Warning);
                await Task.Delay(delay, cancellationToken);
            }
        }

        public static async Task<string> GetStringAsync(string url, CancellationToken cancellationToken = default,
            TimeSpan? timeout = null, int attempts = DefaultAttempts)
        {
            using var response = await GetAsync(url, HttpCompletionOption.ResponseContentRead, cancellationToken, timeout, attempts);
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }

        public static async Task<T> GetJsonAsync<T>(string url, CancellationToken cancellationToken = default,
            TimeSpan? timeout = null, int attempts = DefaultAttempts)
        {
            var json = await GetStringAsync(url, cancellationToken, timeout, attempts);
            return JsonSerializer.Deserialize<T>(json);
        }

        /// <summary>
        /// Download a file to disk with progress. Fails if the server returns an error status
        /// (so error pages are never saved as archives), aborts if no data arrives for 60s,
        /// and restarts the download on transient failures. The partial file is deleted on failure.
        /// </summary>
        public static async Task DownloadFileAsync(string url, string destinationPath, string fileName,
            IProgress<DownloadProgress> progress = null, CancellationToken cancellationToken = default, int attempts = 3)
        {
            var resume = new ResumeState();
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    await DownloadOnce(url, destinationPath, fileName, progress, resume, cancellationToken);
                    return;
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested
                    && attempt < attempts && IsRetryableDownloadError(e))
                {
                    var delay = Backoff(attempt, null);
                    Global.logger?.WriteLine($"Download of {fileName} failed ({Describe(e)}), restarting in {delay.TotalSeconds:0.#}s " +
                        $"(attempt {attempt + 1}/{attempts})...", LoggerType.Warning);
                    await Task.Delay(delay, cancellationToken);
                }
                catch
                {
                    TryDelete(destinationPath);
                    throw;
                }
            }
        }

        private static bool IsRetryableDownloadError(Exception e) =>
            e is TimeoutException || e is IOException
            || (e is HttpRequestException h && (h.StatusCode == null || IsTransient(h.StatusCode.Value)));

        /// <summary>How far each piece of a segmented download got, kept across whole-download retries.</summary>
        private sealed class ResumeState
        {
            public long Length = -1;
            public int ChunkSize;
            public long[] Position; // next byte to fetch for each piece
        }

        private static async Task DownloadOnce(string url, string destinationPath, string fileName,
            IProgress<DownloadProgress> progress, ResumeState resume, CancellationToken cancellationToken)
        {
            using (var response = await GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                var length = response.Content.Headers.ContentLength;
                bool ranges = response.Headers.AcceptRanges.Contains("bytes");
                if (!(length >= SegmentedThreshold && ranges && DownloadConnections > 1))
                {
                    await StreamToFile(response, destinationPath, fileName, progress, cancellationToken);
                    return;
                }
                // Use the address after redirects (gamebanana.com/dl/... -> a filecache server)
                var finalUri = response.RequestMessage?.RequestUri ?? new Uri(url);
                response.Dispose();
                if (await TrySegmented(finalUri, destinationPath, fileName, length.Value, progress, resume, cancellationToken))
                    return;
            }
            // The server advertised ranges but didn't honour them: plain single download
            using var again = await GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await StreamToFile(again, destinationPath, fileName, progress, cancellationToken);
        }

        private static async Task StreamToFile(HttpResponseMessage response, string destinationPath, string fileName,
            IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
        {
            var contentLength = response.Content.Headers.ContentLength;
            using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var destination = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            var buffer = new byte[81920];
            long total = 0;
            var lastReport = DateTime.MinValue;
            using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            while (true)
            {
                stallCts.CancelAfter(DownloadStallTimeout);
                int read;
                try
                {
                    read = await source.ReadAsync(buffer, stallCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"Download of {fileName} stalled (no data for {DownloadStallTimeout.TotalSeconds:0}s)");
                }
                if (read == 0)
                    break;
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                total += read;
                // Throttle progress updates so the UI thread isn't flooded
                if (progress != null && contentLength.HasValue && (DateTime.UtcNow - lastReport).TotalMilliseconds > 100)
                {
                    lastReport = DateTime.UtcNow;
                    progress.Report(new DownloadProgress((float)total / contentLength.Value, total, contentLength.Value, fileName));
                }
            }
            if (contentLength.HasValue && total != contentLength.Value)
                throw new IOException($"Download of {fileName} ended early ({total} of {contentLength.Value} bytes)");
            if (progress != null && contentLength.HasValue)
                progress.Report(new DownloadProgress(1, total, contentLength.Value, fileName));
        }

        private sealed class RangesNotHonouredException : Exception { }

        /// <summary>
        /// Downloads <paramref name="length"/> bytes as fixed-size pieces over several connections, writing each
        /// piece at its offset. Pieces are handed out one at a time, so fast connections take more of them and a
        /// slow one only ever holds up a single piece. A piece that fails or stalls is retried from the byte it
        /// reached, and <paramref name="resume"/> keeps that progress if the whole download has to be retried.
        /// Returns false if the server ignores Range requests.
        /// </summary>
        private static async Task<bool> TrySegmented(Uri uri, string destinationPath, string fileName, long length,
            IProgress<DownloadProgress> progress, ResumeState resume, CancellationToken cancellationToken)
        {
            bool resuming = resume.Length == length && resume.Position != null && File.Exists(destinationPath)
                && new FileInfo(destinationPath).Length == length;
            if (!resuming)
            {
                resume.Length = length;
                resume.ChunkSize = ChunkSize;
                int count = (int)((length + resume.ChunkSize - 1) / resume.ChunkSize);
                resume.Position = Enumerable.Range(0, count).Select(i => (long)i * resume.ChunkSize).ToArray();
            }
            int chunkSize = resume.ChunkSize;
            var position = resume.Position;
            int chunks = position.Length;
            long ChunkEnd(int i) => Math.Min(length, ((long)i + 1) * chunkSize) - 1;
            long done = Enumerable.Range(0, chunks).Sum(i => position[i] - (long)i * chunkSize);
            if (resuming)
                Global.logger?.WriteLine($"Resuming {fileName} ({StringConverters.FormatSize(done)} already downloaded)", LoggerType.Info);
            int next = -1;
            long lastReportTicks = 0;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using (var handle = File.OpenHandle(destinationPath, resuming ? FileMode.Open : FileMode.Create, FileAccess.Write,
                FileShare.None, FileOptions.Asynchronous, preallocationSize: resuming ? 0 : length))
            {
                if (!resuming)
                    RandomAccess.SetLength(handle, length);

                void Added(long bytes)
                {
                    var total = Interlocked.Add(ref done, bytes);
                    var now = DateTime.UtcNow.Ticks;
                    var last = Interlocked.Read(ref lastReportTicks);
                    if (progress != null && now - last > TimeSpan.TicksPerMillisecond * 100
                        && Interlocked.CompareExchange(ref lastReportTicks, now, last) == last)
                        progress.Report(new DownloadProgress((float)total / length, total, length, fileName));
                }

                async Task Worker()
                {
                    var buffer = new byte[81920];
                    while (true)
                    {
                        int index = Interlocked.Increment(ref next);
                        if (index >= chunks)
                            return;
                        long end = ChunkEnd(index);
                        for (int attempt = 1; position[index] <= end; attempt++)
                        {
                            try
                            {
                                await FetchRange(uri, handle, index, position, end, buffer, fileName, Added, cts.Token);
                            }
                            catch (Exception e) when (attempt < PieceAttempts && !cts.IsCancellationRequested && IsRetryableDownloadError(e))
                            {
                                await Task.Delay(Backoff(Math.Min(attempt, 3), null), cts.Token);
                            }
                        }
                    }
                }

                var workers = Enumerable.Range(0, Math.Min(DownloadConnections, chunks)).Select(async _ =>
                {
                    try
                    {
                        await Worker();
                    }
                    catch
                    {
                        cts.Cancel(); // one piece failed for good: stop the others (their progress is kept)
                        throw;
                    }
                }).ToList();
                try
                {
                    await Task.WhenAll(workers);
                }
                catch
                {
                    var errors = workers.Where(t => t.IsFaulted).Select(t => t.Exception.InnerException).ToList();
                    if (errors.Any(e => e is RangesNotHonouredException))
                    {
                        resume.Position = null;
                        return false;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    var real = errors.FirstOrDefault(e => e is not OperationCanceledException) ?? errors.First();
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(real).Throw();
                }
            }
            progress?.Report(new DownloadProgress(1, length, length, fileName));
            return true;
        }

        /// <summary>Fetches piece <paramref name="index"/> from its current position to <paramref name="end"/>, advancing the position as bytes land.</summary>
        private static async Task FetchRange(Uri uri, Microsoft.Win32.SafeHandles.SafeFileHandle handle, int index, long[] position, long end,
            byte[] buffer, string fileName, Action<long> onBytes, CancellationToken cancellationToken)
        {
            long start = position[index];
            using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stallCts.CancelAfter(PieceStallTimeout);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Range = new RangeHeaderValue(start, end);
                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stallCts.Token);
                if (response.StatusCode == HttpStatusCode.OK)
                    throw new RangesNotHonouredException();
                if (!response.IsSuccessStatusCode)
                    throw new HttpStatusException(response.StatusCode, response.ReasonPhrase, null, uri.ToString());
                if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != start
                    || response.Content.Headers.ContentEncoding.Count > 0)
                    throw new RangesNotHonouredException();
                using var source = await response.Content.ReadAsStreamAsync(stallCts.Token);
                while (position[index] <= end)
                {
                    stallCts.CancelAfter(PieceStallTimeout);
                    long offset = position[index];
                    int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, end - offset + 1)), stallCts.Token);
                    if (read == 0)
                        throw new IOException($"Download of {fileName} ended early (piece {index} stopped at byte {offset})");
                    await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read), offset, cancellationToken);
                    position[index] = offset + read; // only after the bytes are written, so a retry never skips any
                    onBytes(read);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Download of {fileName} stalled (no data for {PieceStallTimeout.TotalSeconds:0}s)");
            }
        }

        /// <summary>A short, human-readable explanation of a networking failure.</summary>
        public static string Describe(Exception e)
        {
            switch (e)
            {
                case HttpStatusException s when s.StatusCode == HttpStatusCode.TooManyRequests:
                    return "GameBanana is rate limiting requests, try again in a minute";
                case HttpStatusException s when (int)s.StatusCode >= 500:
                    return $"GameBanana's servers are having trouble ({(int)s.StatusCode} {s.StatusCode})";
                case HttpStatusException s:
                    return $"server returned {(int)s.StatusCode} {s.StatusCode}";
                case TimeoutException t:
                    return t.Message;
                case HttpRequestException h when h.StatusCode == null:
                    return $"couldn't connect, check your internet connection ({h.InnerException?.Message ?? h.Message})";
                case JsonException:
                    return "GameBanana sent a response Unverum couldn't read";
                default:
                    return e.Message;
            }
        }

        private static TimeSpan Backoff(int attempt, TimeSpan? retryAfter)
        {
            if (retryAfter.HasValue)
                return retryAfter.Value > MaxBackoff ? MaxBackoff : retryAfter.Value;
            // 1s, 2s, 4s, 8s... plus jitter so parallel requests don't retry in lockstep
            var seconds = Math.Min(Math.Pow(2, attempt - 1), MaxBackoff.TotalSeconds);
            return TimeSpan.FromSeconds(seconds + Random.Shared.NextDouble() * 0.5);
        }

        private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
        {
            var header = response.Headers.RetryAfter;
            if (header == null)
                return null;
            if (header.Delta.HasValue)
                return header.Delta;
            if (header.Date.HasValue)
            {
                var wait = header.Date.Value - DateTimeOffset.UtcNow;
                return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
            }
            return null;
        }

        private static async Task<string> TryReadBody(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            try
            {
                return await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch
            {
                return null;
            }
        }

        private static string HostOf(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }
    }
}
