using System.Diagnostics;
using MonCore.Monitoring;
using WinMon.Diagnostics;

namespace WinMon;

public partial class MainWindow
{
    private Task _historyWrite = Task.CompletedTask;
    private readonly RestartHistory.SavedChunks _savedHistoryChunks = new();
    private long _lastHistoryCheckpoint = Stopwatch.GetTimestamp();

    internal Task CheckpointDetailedHistory(long? timestamp = null)
    {
        if (_diagnosticMode || IsClosing || !_preferences.KeepHistoryAcrossRestarts || !_historyWrite.IsCompleted)
            return _historyWrite;

        var now = timestamp ?? Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_lastHistoryCheckpoint, now) < TimeSpan.FromMinutes(1)) return _historyWrite;
        _lastHistoryCheckpoint = now;
        return QueueDetailedHistorySave();
    }

    private Task QueueDetailedHistorySave()
    {
        var generation = _performanceRecorder.ActiveGeneration;
        var started = generation == 0 ? 0 : Stopwatch.GetTimestamp();
        var samples = Session.History.Samples;
        if (samples.Count == 0) return _historyWrite;
        var investigation = Session.CaptureInvestigation();
        var snapshotAt = generation == 0 ? 0 : Stopwatch.GetTimestamp();
        var path = _preferenceStore.NormalHistoryPath;
        return QueueHistoryFileWork(() =>
        {
            var saveStarted = generation == 0 ? 0 : Stopwatch.GetTimestamp();
            var saved = RestartHistory.SaveNormal(path, AppInfo.Version, samples, RestartClock.System, investigation,
                _savedHistoryChunks);
            if (generation == 0) return;
            var completed = Stopwatch.GetTimestamp();
            _performanceRecorder.Record(new CheckpointPerformanceObservation(generation, completed, started,
                snapshotAt, saveStarted, completed, samples.Count, saved));
        });
    }

    private Task ClearDetailedHistoryAsync()
    {
        var path = _preferenceStore.NormalHistoryPath;
        if (!_historyWrite.IsCompleted) return QueueHistoryFileWork(() => RestartHistory.DeleteNormal(path));
        RestartHistory.DeleteNormal(path);
        return Task.CompletedTask;
    }

    private Task QueueHistoryFileWork(Action work)
    {
        var previous = _historyWrite;
        return _historyWrite = Task.Run(async () =>
        {
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            work();
        });
    }
}