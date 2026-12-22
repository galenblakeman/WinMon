using System.Collections.Concurrent;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.Mcp.Tests;

/// <summary>A manual clock that reports when the owner arms its 5-second current and 30-second idle timers.</summary>
internal sealed class QueryClock : TimeProvider
{
    internal static readonly DateTimeOffset Origin = new(2026, 11, 22, 0, 0, 0, TimeSpan.Zero);
    private readonly SamplingOwnerTests.ManualClock _inner = new();
    private int _readsBeforeExpiry;
    internal bool SystemTimers { get; set; }
    internal TaskCompletionSource CurrentCreated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource IdleCreated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override long TimestampFrequency => _inner.TimestampFrequency;

    public override long GetTimestamp()
    {
        if (_readsBeforeExpiry > 0 && Interlocked.Decrement(ref _readsBeforeExpiry) == 0)
            Advance(TimeSpan.FromSeconds(3));
        return _inner.GetTimestamp();
    }

    internal void ExpireOnSecondTimestampRead()
    {
        _readsBeforeExpiry = 2;
    }

    public override DateTimeOffset GetUtcNow()
    {
        return Origin.AddTicks(GetTimestamp());
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        // Timed repeated queries must release disposed timers instead of retaining the manual helper's timer history.
        if (SystemTimers) return System.CreateTimer(callback, state, dueTime, period);
        var timer = _inner.CreateTimer(callback, state, dueTime, period);
        if (dueTime == TimeSpan.FromSeconds(5)) CurrentCreated.TrySetResult();
        if (dueTime == TimeSpan.FromSeconds(30)) IdleCreated.TrySetResult();
        return timer;
    }

    internal void Advance(TimeSpan elapsed)
    {
        _inner.Advance(elapsed);
    }
}

/// <summary>A pinned sampling owner fed one queued frame at a time; each query test adds its own frame builders.</summary>
internal abstract class QueryHarness : IAsyncDisposable
{
    private readonly BlockingCollection<CapturedFrame> _frames = new();
    private IAsyncDisposable? _lease;
    internal QueryClock Clock { get; } = new();
    internal SamplingOwner Owner { get; }
    internal DiagnosticTools Tools { get; }

    protected QueryHarness(Func<NetworkTrafficClient>? createTraffic = null)
    {
        Owner = new SamplingOwner(() => new QueuedSource(_frames), Clock, TimeSpan.FromMilliseconds(1), createTraffic);
        Tools = new DiagnosticTools(Owner.Runtime, approveSensitive: _ => true);
    }

    internal static SamplingOwner GuardedOwner()
    {
        return new SamplingOwner(() => throw new AssertionException("Unexpected native collector."), new QueryClock(),
            createTraffic: () => throw new AssertionException("Unexpected traffic."));
    }

    /// <summary>Pins the owner, then runs <paramref name="warm"/>; the harness is disposed if either fails.</summary>
    protected static async Task<T> Start<T>(T harness, Func<T, Task>? warm) where T : QueryHarness
    {
        try
        {
            harness._lease = await harness.Owner.Runtime.AcquireAsync(default);
            if (warm is not null) await warm(harness);
            return harness;
        }
        catch
        {
            await harness.DisposeAsync();
            throw;
        }
    }

    protected DateTimeOffset Advance(TimeSpan elapsed)
    {
        Clock.Advance(elapsed);
        return Clock.GetUtcNow();
    }

    protected async Task PublishFrame(CapturedFrame frame)
    {
        var sequence = Owner.Runtime.ReadAfter(0).LastOrDefault()?.Sequence ?? 0;
        _frames.Add(frame);
        await Owner.Runtime.WaitForChangeAsync(sequence, default).WaitAsync(TimeSpan.FromSeconds(5));
    }

    internal async Task ReleasePin()
    {
        if (_lease is not null)
        {
            await _lease.DisposeAsync();
            _lease = null;
        }
    }

    public virtual async ValueTask DisposeAsync()
    {
        var stop = Owner.StopAsync(default);
        _frames.CompleteAdding();
        await stop.WaitAsync(TimeSpan.FromSeconds(5));
        if (_lease is not null) await _lease.DisposeAsync();
        await Owner.DisposeAsync();
        _frames.Dispose();
    }

    private sealed class QueuedSource(BlockingCollection<CapturedFrame> frames) : IFrameSource
    {
        public CapturedFrame Capture(SamplingOptions options)
        {
            return frames.Take();
        }

        public void Reset()
        {
        }

        // The harness owns the queue until sampling has joined.
        public void Dispose()
        {
        }
    }
}
