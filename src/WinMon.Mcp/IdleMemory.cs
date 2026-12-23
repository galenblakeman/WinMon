namespace WinMon.Mcp;

internal sealed class IdleMemory : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(30);
    private const long AllocationThreshold = 64L * 1024 * 1024;
    private const long CommittedThreshold = 16L * 1024 * 1024;
    private readonly Lock gate = new();
    private readonly ITimer timer;
    private readonly TimeProvider clock;
    private readonly Func<long> allocated;
    private readonly Func<long> committed;
    private readonly Action trim;
    private long baseline;
    private long lastCompletion;
    private int active;
    private bool armed;
    private bool disposed;

    public IdleMemory() : this(TimeProvider.System, () => GC.GetTotalAllocatedBytes(),
        () => GC.GetGCMemoryInfo().TotalCommittedBytes,
        () => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true))
    {
    }

    internal IdleMemory(TimeProvider clock, Func<long> allocated, Func<long> committed, Action trim)
    {
        this.clock = clock;
        this.allocated = allocated;
        this.committed = committed;
        this.trim = trim;
        baseline = allocated();
        timer = clock.CreateTimer(OnIdle, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Begin()
    {
        lock (gate)
        {
            active++;
            if (!armed) return;
            armed = false;
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    public void End()
    {
        lock (gate)
        {
            if (--active != 0 || disposed || allocated() - baseline < AllocationThreshold) return;
            lastCompletion = clock.GetTimestamp();
            armed = true;
            timer.Change(Delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnIdle(object? state)
    {
        lock (gate)
        {
            if (!armed) return;
            // A callback queued before another request may run after it finishes.
            var remaining = Delay - clock.GetElapsedTime(lastCompletion);
            if (remaining > TimeSpan.Zero)
            {
                timer.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }

            armed = false;
            baseline = allocated();
            if (committed() < CommittedThreshold) return;
        }

        trim();
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            armed = false;
            timer.Dispose();
        }
    }
}
