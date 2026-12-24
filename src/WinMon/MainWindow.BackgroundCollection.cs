using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Updates;

namespace WinMon;

public partial class MainWindow
{
    private long _backgroundTrendGeneration;
    private DateTimeOffset _backgroundRecentRestoreEnd;
    private Task _backgroundRecentCatchup = Task.CompletedTask;

    internal Task RefreshBackgroundServiceAfterUpdateAsync() =>
        BackgroundCollectionController.RefreshAfterUpdateAsync(_diagnosticMode,
            static () => UpdateRuntime.IsExpectedRestart, BackgroundCollectionController.UpdateNeededAsync,
            () => IsClosing, static token => BackgroundCollectionController.ApplyAsync("install", token), Lifetime.Token);

    private async void ConfigureBackgroundTrendSource(FlightRecorderWindow? recorder)
    {
        if (recorder is null) return;
        await BackgroundTrendReader.ConfigureSourceAsync(() => !_diagnosticMode && BackgroundTrendReader.Supported,
            static () => Task.Run(BackgroundCollectionController.ReadState), () => _flightRecorder == recorder,
            static () => File.Exists(BackgroundCollection.ArchivePath), recorder.ConfigureTrendSources);
    }

    private Task RestoreBackgroundRecentHistoryAsync() =>
        _diagnosticMode || !BackgroundTrendReader.Supported
            ? Task.CompletedTask
            : RestoreBackgroundRecentHistoryAsync(BackgroundCollection.RecentHistoryPath);

    private async Task RestoreBackgroundRecentHistoryAsync(string path)
    {
        try
        {
            var now = DateTimeOffset.Now;
            var machine = await Task.Run(() => RestartHistory.ReadNormal(path,
                RestartClock.System, now, _preferences.RetentionSeconds, consume: false), Lifetime.Token);
            if (machine is not { } history) return;
            var merged = RecentResourceHistory.Merge(Session.History.Samples, history.Samples,
                RestartClock.System, DateTimeOffset.Now, _preferences.RetentionSeconds, Session.HistoryClockOffset);
            Session.ReplaceRestoredHistory(merged.Samples, merged.LiveOffset);
            System.Diagnostics.Trace.TraceInformation("Startup.BackgroundHistoryRestored samples={0} resourceOnly={1}",
                merged.Samples.Count, merged.Samples.Count(sample => sample.ResourceOnly));
            _backgroundRecentRestoreEnd = history.Samples[^1].Timestamp;
            Session.LiveSampleRecorded += QueueBackgroundRecentCatchup;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            System.Diagnostics.Trace.TraceWarning("Background recent history restore failed: {0}", ex.Message);
        }
    }

    private void QueueBackgroundRecentCatchup(MonitorSample sample)
    {
        if (sample.IsGap || sample.IntervalSeconds <= 0) return;
        Session.LiveSampleRecorded -= QueueBackgroundRecentCatchup;
        _backgroundRecentCatchup = BackgroundRecentCatchup.RunAsync(_backgroundRecentRestoreEnd, sample.Timestamp,
            ReadBackgroundRecentSamplesAsync, token => Task.Delay(BackgroundRecentCatchup.Delay, token),
            () => !IsClosing, PublishBackgroundRecentCatchup, Lifetime.Token);
    }

    private void PublishBackgroundRecentCatchup(IReadOnlyList<MonitorSample> samples)
    {
        var imported = Session.BackfillResourceHistory(samples, RestartClock.System, DateTimeOffset.Now);
        if (imported == 0) return;
        if (SelectedSample is { } selected &&
            !Session.History.Samples.Contains(selected, ReferenceEqualityComparer.Instance))
            SelectedSample = null;
        RefreshPresentation();
        System.Diagnostics.Trace.TraceInformation("Startup.BackgroundHistoryCaughtUp samples={0}", imported);
    }

    private Task<IReadOnlyList<MonitorSample>> ReadBackgroundRecentSamplesAsync(CancellationToken token) =>
        ReadBackgroundRecentSamplesAsync(DateTimeOffset.Now, _preferences.RetentionSeconds, token);

    internal static async Task<IReadOnlyList<MonitorSample>> ReadBackgroundRecentSamplesAsync(
        DateTimeOffset now, int retentionSeconds, CancellationToken token)
    {
        var restored = await Task.Run(() => RestartHistory.ReadNormal(BackgroundCollection.RecentHistoryPath,
            RestartClock.System, now, retentionSeconds, consume: false), token);
        return restored?.Samples ?? [];
    }

    private Task ReadBackgroundTrendsAsync(FlightRecorderWindow recorder, long generation) =>
        BackgroundTrendReader.RefreshAsync(static token => Task.Run(() => LoadBackgroundArchiveAsync(token), token),
            TimeProvider.System, () => BackgroundTrendReader.IsCurrent(generation, _backgroundTrendGeneration,
                _flightRecorder == recorder, () => recorder.ShowsMachineTrends), recorder.UpdateTrends, Lifetime.Token);

    internal static Task<ResourceTrendArchive> LoadBackgroundArchiveAsync(CancellationToken token)
    {
        var path = BackgroundCollection.ArchivePath;
        // File.Exists returns false for access denied. Preserve the difference for the History notice.
        try { _ = File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult(new ResourceTrendArchive());
        }
        return ResourceTrendArchive.LoadAsync(path, token);
    }
}
