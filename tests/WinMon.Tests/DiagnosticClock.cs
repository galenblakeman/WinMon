namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    private sealed class DiagnosticClock : TimeProvider
    {
        private readonly List<DelayTimer> _timers = [];
        private TaskCompletionSource _scheduled = NewSignal();
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            return Interlocked.Read(ref _ticks);
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan)
                throw new InvalidOperationException("Diagnostic waits use one-shot timers.");
            lock (_timers)
            {
                var timer = new DelayTimer(this, callback, state, dueTime, _ticks + dueTime.Ticks);
                _timers.Add(timer);
                _scheduled.TrySetResult();
                _scheduled = NewSignal();
                return timer;
            }
        }

        internal async Task WaitForDelayAsync(TimeSpan duration, CancellationToken cancellationToken, int count)
        {
            while (true)
            {
                Task scheduled;
                lock (_timers)
                {
                    if (_timers.Count(timer => timer.Duration == duration) >= count) return;
                    scheduled = _scheduled.Task;
                }

                await scheduled.WaitAsync(cancellationToken);
            }
        }

        internal void Advance(TimeSpan duration)
        {
            DelayTimer[] due;
            lock (_timers)
            {
                var now = Interlocked.Add(ref _ticks, duration.Ticks);
                due = _timers.Where(timer => timer.Due <= now).ToArray();
                foreach (var timer in due) _timers.Remove(timer);
            }

            foreach (var timer in due) timer.Fire();
        }

        private static TaskCompletionSource NewSignal()
        {
            return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private sealed class DelayTimer(
            DiagnosticClock clock,
            TimerCallback callback,
            object? state,
            TimeSpan duration,
            long due) : ITimer
        {
            private TimerCallback? _callback = callback;
            internal TimeSpan Duration { get; } = duration;
            internal long Due { get; } = due;

            internal void Fire()
            {
                Interlocked.Exchange(ref _callback, null)?.Invoke(state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                throw new NotSupportedException();
            }

            public void Dispose()
            {
                Interlocked.Exchange(ref _callback, null);
                lock (clock._timers)
                {
                    clock._timers.Remove(this);
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}