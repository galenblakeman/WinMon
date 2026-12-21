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
    private bool _rejected;
    private DateTimeOffset? _waitUntil;
    private Task _write = Task.CompletedTask;
    private long? _lastWrite;
    private bool _dirty;
    private volatile bool _checkpointFailed;

    internal bool CheckpointFailed => _checkpointFailed;

    internal CollectionRecentRecorder(string path, TimeProvider clock)
    {
        _path = path;
        _clock = clock;
        // The session holds the exclusive writer lock, so abandoned write temporaries can be removed.
        var restored = RestartHistory.ReadNormalCheckpoint(path, RestartClock.System, clock.GetUtcNow(),
            RecentResourceHistory.RetentionSeconds);
        if (restored is not { } history)
        {
            // An expired valid snapshot may be replaced; a rejected one must survive until explicit clear.
            if (File.Exists(path))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    var contents = RestartHistory.ReadNormalArchive(stream, RestartClock.System);
                    var newest = contents is { Samples.Count: > 0 } ? contents.Samples[^1].Timestamp : (DateTimeOffset?)null;
                    _rejected = newest is not { } last ||
                        (clock.GetUtcNow() - last).TotalSeconds < RecentResourceHistory.RetentionSeconds;
                    // A snapshot newer than a clock that is behind stays until the clock passes it, then is replaced.
                    if (newest > clock.GetUtcNow()) _waitUntil = newest;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                                 or OverflowException)
                {
                    _rejected = true;
                    Trace.TraceWarning("Background recent history could not be validated: {0}", error);
                }
            }
            _checkpointFailed = _rejected && _waitUntil is null;
            return;
        }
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
        if (_rejected)
        {
            if (_waitUntil is not { } until || _clock.GetUtcNow() <= until) return;
            _rejected = false;
            _waitUntil = null;
        }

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
