using System.Diagnostics;
using MonCore.Monitoring;

namespace WinMon.CollectionService;

/// <summary>One bounded resource-only snapshot writer, independent of the minute-archive cadence.</summary>
internal sealed class CollectionRecentRecorder
{
    private readonly MonitorHistory _history = new(RecentResourceHistory.RetentionSeconds);
    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly long _offset;
    private Task _write = Task.CompletedTask;
    private long? _lastWrite;
    private bool _dirty;
    private volatile bool _checkpointFailed;

    internal bool CheckpointFailed => _checkpointFailed;

    internal CollectionRecentRecorder(string path, TimeProvider clock)
    {
        _path = path;
        _clock = clock;
        var restored = RestartHistory.ReadNormal(path, RestartClock.System, clock.GetUtcNow(),
            RecentResourceHistory.RetentionSeconds, consume: false);
        if (restored is not { } history) return;
        _offset = history.LiveOffset;
        foreach (var sample in history.Samples) _history.Add(sample);
    }

    internal void Record(MonitorSample sample)
    {
        _history.Add(sample with { ResourceOnly = true, Processes = [], CompactedProcesses = 0,
            MonotonicTimestamp = checked(sample.MonotonicTimestamp + _offset) });
        _dirty = true;
        if (!_write.IsCompleted || _lastWrite is { } last && _clock.GetElapsedTime(last) < TimeSpan.FromSeconds(8))
            return;
        QueueWrite();
    }

    internal async Task FlushAsync()
    {
        await _write.ConfigureAwait(false);
        if (_dirty) QueueWrite();
        await _write.ConfigureAwait(false);
        if (_checkpointFailed) throw new IOException("Background recent history final checkpoint failed.");
    }

    private void QueueWrite()
    {
        var snapshot = _history.Samples;
        _lastWrite = _clock.GetTimestamp();
        _dirty = false;
        _write = Task.Run(() =>
        {
            _checkpointFailed = !RestartHistory.SaveNormal(_path,
                typeof(CollectionRecentRecorder).Assembly.GetName().Version!.ToString(), snapshot, RestartClock.System);
            if (_checkpointFailed)
                Trace.TraceWarning("Background recent history checkpoint failed.");
        });
    }
}
