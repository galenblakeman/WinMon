using System.Diagnostics;
using MonCore.Monitoring;

namespace WinMon.CollectionService;

internal sealed class CollectionRecorder(
    ResourceTrendArchive archive,
    TimeProvider clock,
    Func<ResourceTrendArchiveState, Task> save,
    Action<DateTimeOffset, bool> writeHealth)
{
    private DateTimeOffset _lastSample = DateTimeOffset.MinValue;
    private long? _lastCheckpoint;
    private long? _lastHealth;
    private Task? _checkpoint;
    private bool _checkpointFailed;
    private bool _dirty;

    internal async Task RunAsync(Func<CancellationToken, ValueTask<bool>> waitForTick,
        Func<MonitorSample?> sample, CancellationToken token)
    {
        try
        {
            while (await waitForTick(token).ConfigureAwait(false))
                if (sample() is { } reading) Record(reading);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    internal void Record(MonitorSample sample)
    {
        AddReading(sample);
        if (_checkpoint is { IsCompleted: true }) ObserveCompletedCheckpoint();
        if (_checkpoint is null && _dirty && Due(_lastCheckpoint, TimeSpan.FromMinutes(1)))
        {
            _checkpoint = save(archive.Snapshot());
            _lastCheckpoint = clock.GetTimestamp();
            _dirty = false;
        }
        if (_lastSample != DateTimeOffset.MinValue && Due(_lastHealth, TimeSpan.FromSeconds(8)))
        {
            writeHealth(_lastSample, _checkpointFailed);
            _lastHealth = clock.GetTimestamp();
        }
    }

    internal async Task FlushAsync()
    {
        if (_checkpoint is { } pending)
        {
            // Observe the in-flight write before taking a new snapshot so it cannot overwrite the final one.
            await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            ObserveCompletedCheckpoint();
        }
        if (_dirty) await save(archive.Snapshot()).ConfigureAwait(false);
    }

    private void AddReading(MonitorSample sample)
    {
        if (sample.IsGap) archive.BreakContinuity();
        if (sample.IntervalSeconds is not > 0 || !HasReading(sample)) return;
        archive.Add(sample);
        _lastSample = sample.Timestamp;
        _dirty = true;
    }

    private static bool HasReading(MonitorSample sample)
    {
        var resources = sample.Resources;
        return sample.TotalCpuPercent.HasValue || resources.TotalMemoryBytes > 0 ||
               resources.DiskActivePercent.HasValue || resources.SecondaryDiskActivePercent.HasValue ||
               resources.ReceiveBytesPerSecond.HasValue ||
               resources.GpuPercent.HasValue;
    }

    private bool Due(long? last, TimeSpan interval) =>
        last is null || clock.GetElapsedTime(last.Value) >= interval;

    private void ObserveCompletedCheckpoint()
    {
        if (_checkpoint is not { } completed) return;
        try
        {
            completed.GetAwaiter().GetResult();
            _checkpointFailed = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _checkpointFailed = _dirty = true;
            Trace.TraceWarning("Background collection checkpoint failed: {0}", error);
        }
        _checkpoint = null;
    }
}
