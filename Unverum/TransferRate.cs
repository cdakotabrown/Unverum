using System;
using System.Collections.Generic;

namespace Unverum
{
    /// <summary>Download speed over the last few seconds, and a time-remaining estimate from it.</summary>
    public sealed class TransferRate
    {
        private readonly Queue<(DateTime At, long Bytes)> samples = new();
        private readonly TimeSpan window;

        public TransferRate(TimeSpan? window = null) => this.window = window ?? TimeSpan.FromSeconds(5);

        public void Add(DateTime at, long totalBytes)
        {
            samples.Enqueue((at, totalBytes));
            while (samples.Count > 2 && at - samples.Peek().At > window)
                samples.Dequeue();
        }

        /// <summary>Bytes per second across the window, or null until there's enough to tell.</summary>
        public double? BytesPerSecond
        {
            get
            {
                if (samples.Count < 2)
                    return null;
                var first = samples.Peek();
                (DateTime At, long Bytes) last = default;
                foreach (var s in samples)
                    last = s;
                var seconds = (last.At - first.At).TotalSeconds;
                return seconds < 0.5 ? null : Math.Max(0, (last.Bytes - first.Bytes) / seconds);
            }
        }

        /// <summary>" • 1.2 MB/s • 1m 05s left", " • waiting for server..." or "" when unknown.</summary>
        public string Describe(long remainingBytes)
        {
            var speed = BytesPerSecond;
            if (speed == null)
                return "";
            if (speed < 1)
                return " • waiting for server...";
            var left = TimeSpan.FromSeconds(Math.Ceiling(remainingBytes / speed.Value));
            var eta = left.TotalHours >= 1 ? $"{(int)left.TotalHours}h {left.Minutes:00}m"
                : left.TotalMinutes >= 1 ? $"{(int)left.TotalMinutes}m {left.Seconds:00}s"
                : $"{left.Seconds}s";
            return $" • {StringConverters.FormatSize((long)speed.Value)}/s • {eta} left";
        }
    }
}
