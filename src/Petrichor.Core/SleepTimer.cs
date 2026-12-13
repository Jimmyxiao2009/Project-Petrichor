using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Petrichor.Core
{
    public sealed class SleepTimer : IDisposable
    {
        private readonly object sync = new object();
        private readonly Stopwatch clock = new Stopwatch();
        private CancellationTokenSource active;
        private TimeSpan duration;
        private bool disposed;

        public TimeSpan? Remaining
        {
            get
            {
                lock (sync)
                {
                    if (active == null) return null;
                    var left = duration - clock.Elapsed;
                    return left > TimeSpan.Zero ? left : TimeSpan.Zero;
                }
            }
        }

        public Task Schedule(TimeSpan? delay, Action pause)
        {
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException(nameof(SleepTimer));
                if (delay.HasValue && (delay.Value <= TimeSpan.Zero || delay.Value.TotalMilliseconds > int.MaxValue))
                    throw new ArgumentOutOfRangeException(nameof(delay));
                Cancel();
                if (!delay.HasValue) return Task.CompletedTask;
                duration = delay.Value;
                clock.Restart();
                active = new CancellationTokenSource();
                return WaitAsync(active, duration, pause);
            }
        }

        private async Task WaitAsync(CancellationTokenSource owner, TimeSpan delay, Action pause)
        {
            try { await Task.Delay(delay, owner.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            lock (sync)
            {
                if (active != owner) return;
                active = null;
                clock.Stop();
                owner.Dispose();
                pause();
            }
        }

        private void Cancel()
        {
            var old = active;
            active = null;
            clock.Reset();
            old?.Cancel();
            old?.Dispose();
        }

        public void Dispose()
        {
            lock (sync) { disposed = true; Cancel(); }
        }
    }
}
