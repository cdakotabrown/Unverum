using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Unverum
{
    /// <summary>
    /// Loads web images once and keeps them: decoded bitmaps in memory (LRU, capped by decoded size) and the
    /// downloaded bytes on disk (capped by total size). Several requests for the same image share one download.
    /// </summary>
    public static class ImageCache
    {
        public static string DiskFolder { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Unverum", "ImageCache");
        public static long MemoryBudgetBytes { get; set; } = 256L * 1024 * 1024;
        public static long DiskBudgetBytes { get; set; } = 300L * 1024 * 1024;
        // GameBanana image file names are content hashes, but avatars and icons can be replaced in place
        public static TimeSpan DiskMaxAge { get; set; } = TimeSpan.FromDays(30);

        private static readonly object gate = new();
        private static readonly LinkedList<(string Key, BitmapSource Image, long Cost)> lru = new();
        private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Image, long Cost)>> byKey = new();
        private static readonly Dictionary<string, Task<BitmapSource>> inFlight = new();
        private static long memoryUsed;

        public static long MemoryUsed { get { lock (gate) return memoryUsed; } }
        /// <summary>Downloads and disk reads since start (for tests).</summary>
        public static int Downloads => downloads;
        private static int downloads;

        /// <summary>The image, or null if <paramref name="uri"/> isn't an absolute http(s)/pack/file URI or it can't be loaded.</summary>
        /// <param name="decodeHeight">Decode to this many pixels high (0 = full size). Much less memory for thumbnails.</param>
        public static Task<BitmapSource> GetAsync(Uri uri, int decodeHeight = 0)
        {
            if (uri == null || !uri.IsAbsoluteUri)
                return Task.FromResult<BitmapSource>(null);
            var key = $"{decodeHeight}|{uri.AbsoluteUri}";
            lock (gate)
            {
                if (byKey.TryGetValue(key, out var node))
                {
                    lru.Remove(node);
                    lru.AddFirst(node);
                    return Task.FromResult(node.Value.Image);
                }
                if (inFlight.TryGetValue(key, out var pending))
                    return pending;
                var task = Task.Run(() => LoadAsync(uri, decodeHeight));
                inFlight[key] = task;
                _ = task.ContinueWith(t =>
                {
                    lock (gate)
                    {
                        inFlight.Remove(key);
                        if (t.Status == TaskStatus.RanToCompletion && t.Result != null)
                            Remember(key, t.Result);
                    }
                }, TaskScheduler.Default);
                return task;
            }
        }

        public static void ClearMemory()
        {
            lock (gate)
            {
                lru.Clear();
                byKey.Clear();
                memoryUsed = 0;
            }
        }

        private static void Remember(string key, BitmapSource image)
        {
            long cost = Math.Max(1L, (long)image.PixelWidth * image.PixelHeight * 4);
            if (byKey.ContainsKey(key) || cost > MemoryBudgetBytes)
                return;
            byKey[key] = lru.AddFirst((key, image, cost));
            memoryUsed += cost;
            while (memoryUsed > MemoryBudgetBytes && lru.Last != null)
            {
                var last = lru.Last.Value;
                lru.RemoveLast();
                byKey.Remove(last.Key);
                memoryUsed -= last.Cost;
            }
        }

        private static async Task<BitmapSource> LoadAsync(Uri uri, int decodeHeight)
        {
            try
            {
                byte[] bytes;
                if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                    bytes = await GetBytesAsync(uri);
                else if (uri.IsFile)
                    bytes = await File.ReadAllBytesAsync(uri.LocalPath);
                else if (uri.Scheme == "pack")
                {
                    var info = Application.GetResourceStream(uri);
                    if (info == null)
                        return null;
                    using var ms = new MemoryStream();
                    using (var s = info.Stream)
                        await s.CopyToAsync(ms);
                    bytes = ms.ToArray();
                }
                else
                    return null;
                return Decode(bytes, decodeHeight);
            }
            catch (Exception e)
            {
                Global.logger?.WriteLine($"Couldn't load image {uri} ({Net.Describe(e)})", LoggerType.Warning);
                return null;
            }
        }

        internal static BitmapSource Decode(byte[] bytes, int decodeHeight)
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad; // read everything now so the stream can go
            bitmap.StreamSource = new MemoryStream(bytes);
            if (decodeHeight > 0)
                bitmap.DecodePixelHeight = decodeHeight;
            bitmap.EndInit();
            bitmap.Freeze(); // usable from the UI thread
            return bitmap;
        }

        internal static string DiskPath(Uri uri)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
            return Path.Combine(DiskFolder, hash[..32].ToLowerInvariant() + ".img");
        }

        private static async Task<byte[]> GetBytesAsync(Uri uri)
        {
            var path = DiskPath(uri);
            var file = new FileInfo(path);
            bool haveCopy = file.Exists && file.Length > 0;
            if (haveCopy && DateTime.UtcNow - file.LastWriteTimeUtc < DiskMaxAge)
            {
                try
                {
                    var cached = await File.ReadAllBytesAsync(path);
                    File.SetLastAccessTimeUtc(path, DateTime.UtcNow); // most recently used survive TrimDisk
                    return cached;
                }
                catch (IOException)
                {
                    // Being written by another request; fall through to download
                }
            }
            byte[] bytes;
            try
            {
                Interlocked.Increment(ref downloads);
                using var response = await Net.GetAsync(uri.AbsoluteUri, attempts: 2, timeout: TimeSpan.FromSeconds(20));
                bytes = await response.Content.ReadAsByteArrayAsync();
            }
            catch when (haveCopy)
            {
                // Offline or GameBanana is down: an old copy beats nothing
                return await File.ReadAllBytesAsync(path);
            }
            try
            {
                Directory.CreateDirectory(DiskFolder);
                var temp = $"{path}.{Guid.NewGuid():N}.tmp";
                await File.WriteAllBytesAsync(temp, bytes);
                File.Move(temp, path, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Caching is best-effort
            }
            return bytes;
        }

        /// <summary>Deletes the oldest cached files until the disk cache is under budget. Safe to run in the background.</summary>
        public static void TrimDisk()
        {
            try
            {
                var dir = new DirectoryInfo(DiskFolder);
                if (!dir.Exists)
                    return;
                foreach (var temp in dir.EnumerateFiles("*.tmp").Where(f => DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromHours(1)))
                    temp.Delete();
                var files = dir.EnumerateFiles("*.img")
                    .OrderByDescending(f => f.LastAccessTimeUtc > f.LastWriteTimeUtc ? f.LastAccessTimeUtc : f.LastWriteTimeUtc).ToList();
                long total = 0;
                foreach (var f in files)
                {
                    total += f.Length;
                    if (total > DiskBudgetBytes)
                        f.Delete();
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// Attached properties that load an Image's or ImageBrush's picture through <see cref="ImageCache"/>:
    /// <c>local:CachedImage.Source="{Binding Uri}" local:CachedImage.DecodeHeight="168"</c>.
    /// If the source changes before a load finishes, the stale result is dropped.
    /// </summary>
    public static class CachedImage
    {
        public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
            "Source", typeof(Uri), typeof(CachedImage), new PropertyMetadata(null, OnChanged));
        public static readonly DependencyProperty DecodeHeightProperty = DependencyProperty.RegisterAttached(
            "DecodeHeight", typeof(int), typeof(CachedImage), new PropertyMetadata(0, OnChanged));

        public static Uri GetSource(DependencyObject d) => (Uri)d.GetValue(SourceProperty);
        public static void SetSource(DependencyObject d, Uri value) => d.SetValue(SourceProperty, value);
        public static int GetDecodeHeight(DependencyObject d) => (int)d.GetValue(DecodeHeightProperty);
        public static void SetDecodeHeight(DependencyObject d, int value) => d.SetValue(DecodeHeightProperty, value);

        private static void Apply(DependencyObject d, ImageSource image)
        {
            if (d is Image img)
                img.Source = image;
            else if (d is ImageBrush brush && !brush.IsFrozen)
                brush.ImageSource = image;
        }

        private static async void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var uri = GetSource(d);
            var height = GetDecodeHeight(d);
            Apply(d, null);
            if (uri == null)
                return;
            var image = await ImageCache.GetAsync(uri, height);
            // Recycled or changed while loading
            if (!Equals(GetSource(d), uri) || GetDecodeHeight(d) != height)
                return;
            Apply(d, image);
        }
    }
}
