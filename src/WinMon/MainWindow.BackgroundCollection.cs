using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Updates;

namespace WinMon;

public partial class MainWindow
{
    private long _backgroundTrendGeneration;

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

    private async Task RestoreBackgroundRecentHistoryAsync()
    {
        if (_diagnosticMode || !BackgroundTrendReader.Supported) return;
        try
        {
            var now = DateTimeOffset.Now;
            var machine = await Task.Run(() => RestartHistory.ReadNormal(BackgroundCollection.RecentHistoryPath,
                RestartClock.System, now, _preferences.RetentionSeconds, consume: false), Lifetime.Token);
            if (machine is not { } history) return;
            var merged = RecentResourceHistory.Merge(Session.History.Samples, history.Samples,
                RestartClock.System, DateTimeOffset.Now, _preferences.RetentionSeconds, Session.HistoryClockOffset);
            Session.ReplaceRestoredHistory(merged.Samples, merged.LiveOffset);
            System.Diagnostics.Trace.TraceInformation("Startup.BackgroundHistoryRestored samples={0} resourceOnly={1}",
                merged.Samples.Count, merged.Samples.Count(sample => sample.ResourceOnly));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            System.Diagnostics.Trace.TraceWarning("Background recent history restore failed: {0}", ex.Message);
        }
    }

    private Task ReadBackgroundTrendsAsync(FlightRecorderWindow recorder, long generation) =>
        BackgroundTrendReader.RefreshAsync(static token => Task.Run(() => LoadBackgroundArchiveAsync(token), token),
            TimeProvider.System, () => BackgroundTrendReader.IsCurrent(generation, _backgroundTrendGeneration,
                _flightRecorder == recorder, () => recorder.ShowsMachineTrends), recorder.UpdateTrends, Lifetime.Token);

    private static Task<ResourceTrendArchive> LoadBackgroundArchiveAsync(CancellationToken token)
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
