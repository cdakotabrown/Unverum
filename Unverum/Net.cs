using System;
using System.IO;
using System.Net;
using System.Net.Http;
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
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    await DownloadOnce(url, destinationPath, fileName, progress, cancellationToken);
                    return;
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested
                    && attempt < attempts
                    && (e is TimeoutException || e is IOException
                        || (e is HttpRequestException h && (h.StatusCode == null || IsTransient(h.StatusCode.Value)))))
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

        private static async Task DownloadOnce(string url, string destinationPath, string fileName,
            IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
        {
            using var response = await GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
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
