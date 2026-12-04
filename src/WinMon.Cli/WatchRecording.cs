using System.Diagnostics;
using MonCore.Monitoring;

namespace WinMon.Cli;

internal sealed class WatchRecording : IDisposable
{
    private readonly string? _historyPath, _trendsPath;
    private readonly FileStream? _historyLock, _trendsLock;
    private readonly ResourceTrendArchive? _trends;
    private Task _trendWrite = Task.CompletedTask;
    private long _lastCheckpoint = Stopwatch.GetTimestamp();
    private bool _dirty;

    internal WatchRecording(MonitorSession session, string directory, bool history, bool trends)
    {
        Directory.CreateDirectory(directory);
        try
        {
            if (history)
            {
                _historyPath = Path.Combine(directory, HistoryCommands.CliHistoryFile);
                _historyLock = Lock(_historyPath);
                if (File.Exists(_historyPath))
                {
                    var restored = RestartHistory.ReadNormal(_historyPath, RestartClock.System, DateTimeOffset.UtcNow,
                        session.History.Capacity, false);
                    if (restored is { } saved)
                    {
                        session.SetHistoryClockOffset(saved.LiveOffset);
                        foreach (var sample in saved.Samples) session.Record(sample);
                        session.RestoreInvestigation(saved.Investigation);
                    }
                }
            }

            if (trends)
            {
                _trendsPath = Path.Combine(directory, HistoryCommands.CliTrendsFile);
                _trendsLock = Lock(_trendsPath);
                _trends = File.Exists(_trendsPath)
                    ? ResourceTrendArchive.LoadAsync(_trendsPath).GetAwaiter().GetResult()
                    : new ResourceTrendArchive();
                _trends.BreakContinuity();
                session.LiveSampleRecorded += RecordTrend;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static FileStream Lock(string path)
    {
        return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private void RecordTrend(MonitorSample sample)
    {
        _trends!.Add(sample);
        _dirty = true;
        if (Stopwatch.GetElapsedTime(_lastCheckpoint) < TimeSpan.FromMinutes(1) || !_trendWrite.IsCompleted) return;
        Checkpoint();
    }

    private void Checkpoint()
    {
        if (_trendWrite.Exception is { } failure)
        {
            Trace.TraceError("CLI resource trend checkpoint failed: {0}", failure);
            _dirty = true;
        }

        if (!_dirty) return;
        _lastCheckpoint = Stopwatch.GetTimestamp();
        _dirty = false;
        var snapshot = _trends!.Snapshot();
        _trendWrite = Task.Run(() => ResourceTrendArchive.SaveAsync(_trendsPath!, snapshot));
    }

    internal void Save(MonitorSession session)
    {
        try
        {
            if (_historyPath is not null && session.HasLiveSample && session.History.Samples.Count > 0 &&
                !RestartHistory.SaveNormal(_historyPath, typeof(WatchRecording).Assembly.GetName().Version!.ToString(),
                    session.History.Samples, RestartClock.System, session.CaptureInvestigation()))
                throw new IOException(Strings.CliRecordingSaveFailed);
        }
        finally
        {
            try
            {
                _trendWrite.GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                _dirty = true;
            }

            Checkpoint();
            _trendWrite.GetAwaiter().GetResult();
        }
    }

    public void Dispose()
    {
        _trendsLock?.Dispose();
        _historyLock?.Dispose();
    }
}