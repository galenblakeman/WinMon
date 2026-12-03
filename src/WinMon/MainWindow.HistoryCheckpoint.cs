using System.Diagnostics;
using MonCore.Monitoring;

namespace WinMon;

public partial class MainWindow
{
    private Task _historyWrite = Task.CompletedTask;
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
        var samples = Session.History.Samples;
        if (samples.Count == 0) return _historyWrite;
        var investigation = Session.CaptureInvestigation();
        var path = _preferenceStore.NormalHistoryPath;
        return QueueHistoryFileWork(() =>
            RestartHistory.SaveNormal(path, AppInfo.Version, samples, RestartClock.System, investigation));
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
