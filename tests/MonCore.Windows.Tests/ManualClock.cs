using NUnit.Framework;

namespace MonCore.Windows.Tests;

/// <summary>A clock whose time and one-shot timers advance only when a test says so.</summary>
internal sealed class ManualClock : TimeProvider, IDisposable
{
    private readonly List<ManualTimer> _timers = [];
    private readonly SemaphoreSlim _created = new(0);
    private long _ticks;
    public int Created { get; private set; }
    public int Reads { get; private set; }
    public List<TimeSpan> Delays { get; } = [];
    public Action<int>? OnRead { get; set; }

    public int Pending
    {
        get
        {
            lock (_timers)
            {
                return _timers.Count;
            }
        }
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp()
    {
        var reads = ++Reads;
        OnRead?.Invoke(reads);
        return Interlocked.Read(ref _ticks);
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Assert.That(period, Is.EqualTo(Timeout.InfiniteTimeSpan));
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        lock (_timers)
        {
            _timers.Add(timer);
            Delays.Add(dueTime);
            Created++;
        }

        _created.Release();
        return timer;
    }

    public async Task NextTimer()
    {
        Assert.That(await _created.WaitAsync(TimeSpan.FromSeconds(5)), Is.True,
            "The operation must register its controlled polling delay.");
    }

    public void Advance(TimeSpan elapsed)
    {
        ManualTimer[] due;
        lock (_timers)
        {
            Interlocked.Add(ref _ticks, elapsed.Ticks);
            due = _timers.Where(timer => timer.Due <= _ticks).ToArray();
            foreach (var timer in due) timer.Due = long.MaxValue;
        }

        foreach (var timer in due) timer.Fire();
    }

    public void Dispose()
    {
        lock (_timers)
        {
            foreach (var timer in _timers.ToArray()) timer.Dispose();
        }

        _created.Dispose();
    }

    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        internal long Due = long.MaxValue;
        private bool _disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Assert.That(period, Is.EqualTo(Timeout.InfiniteTimeSpan));
            lock (clock._timers)
            {
                if (_disposed) return false;
                Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock._ticks + dueTime.Ticks;
                return true;
            }
        }

        internal void Fire()
        {
            callback(state);
        }

        public void Dispose()
        {
            lock (clock._timers)
            {
                _disposed = true;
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
