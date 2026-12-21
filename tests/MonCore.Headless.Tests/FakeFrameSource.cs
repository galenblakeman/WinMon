using MonCore.Monitoring;

namespace MonCore.Headless.Tests;

/// <summary>Returns empty samples and records captures, their overlap and disposal.</summary>
internal sealed class FakeFrameSource(double intervalSeconds = 0, ManualResetEventSlim? releaseCapture = null)
    : IFrameSource
{
    private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _captures;
    private int _active;
    private int _maxConcurrent;

    public TaskCompletionSource CaptureEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Captures => Volatile.Read(ref _captures);
    public int MaxConcurrentCaptures => Volatile.Read(ref _maxConcurrent);
    public bool Disposed => _disposed.Task.IsCompleted;
    public Task Disposal => _disposed.Task;

    public CapturedFrame Capture(SamplingOptions options)
    {
        Interlocked.Increment(ref _captures);
        var active = Interlocked.Increment(ref _active);
        for (var max = Volatile.Read(ref _maxConcurrent); active > max;)
        {
            var seen = Interlocked.CompareExchange(ref _maxConcurrent, active, max);
            if (seen == max) break;
            max = seen;
        }

        try
        {
            CaptureEntered.TrySetResult();
            if (releaseCapture is not null && !releaseCapture.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("The test did not release the capture.");
            return new CapturedFrame(new MonitorSample(DateTimeOffset.UtcNow, 1, [], 0)
                { IntervalSeconds = intervalSeconds });
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }

    public void Reset() { }
    public void Dispose() => _disposed.TrySetResult();
}
