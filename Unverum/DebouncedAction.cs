using System;
using System.Threading;

namespace Unverum
{
    /// <summary>
    /// Runs an action once after a burst of requests has gone quiet for <c>delay</c>.
    /// <see cref="Flush"/> runs a pending action immediately (used on exit so nothing is lost).
    /// </summary>
    public sealed class DebouncedAction : IDisposable
    {
        private readonly Action action;
        private readonly Action flushAction;
        private readonly TimeSpan delay;
        private readonly Timer timer;
        private readonly object gate = new();
        private bool pending;

        /// <param name="flushAction">What <see cref="Flush"/> runs instead of <paramref name="action"/>, if different
        /// (e.g. a direct write that can't wait on a busy UI thread during exit).</param>
        public DebouncedAction(Action action, TimeSpan delay, Action flushAction = null)
        {
            this.action = action;
            this.flushAction = flushAction ?? action;
            this.delay = delay;
            timer = new Timer(_ => Fire(), null, Timeout.Infinite, Timeout.Infinite);
        }

        public bool IsPending
        {
            get { lock (gate) return pending; }
        }

        /// <summary>Schedules the action, pushing it back if one is already scheduled.</summary>
        public void Request()
        {
            lock (gate)
            {
                pending = true;
                timer.Change(delay, Timeout.InfiniteTimeSpan);
            }
        }

        /// <summary>Runs the action now on the calling thread if one is pending.</summary>
        public void Flush()
        {
            lock (gate)
            {
                if (!pending)
                    return;
                pending = false;
                timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
            flushAction();
        }

        private void Fire()
        {
            lock (gate)
            {
                if (!pending)
                    return;
                pending = false;
            }
            action();
        }

        public void Dispose() => timer.Dispose();
    }
}
