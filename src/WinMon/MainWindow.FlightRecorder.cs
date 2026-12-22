using System.Windows;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;

namespace WinMon;

public partial class MainWindow
{
    internal FlightRecorderWindow? _flightRecorder;

    private void OnFlightRecorder(object sender, RoutedEventArgs e)
    {
        OpenFlightRecorder();
    }

    internal void OpenFlightRecorder()
    {
        if (_flightRecorder is { } existing)
        {
            existing.ShowExplainSpike(_preferences.Ai.Enabled && !CompactMode);
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        var samples = Session.History.Samples;
        var eventReader = FlightRecorderEventReader ??
                          ((DateTimeOffset start, DateTimeOffset end, CancellationToken cancellation) => Task.Run(() =>
                              new WindowsHistoryEventReader().Read(start, end, cancellation), cancellation));
        var recorder = new FlightRecorderWindow(samples, IncidentTimeline.CaptureChanges(samples, Session.UsageHistory),
                Session.Connections.Captures, eventReader, _preferences.TemperatureChartsEnabled)
            { Owner = this, TemperatureUnit = _preferences.TemperatureUnit };
        recorder.ConfigureEventsSidebar(_preferences.HistoryEventsCollapsed, _preferences.HistoryEventsRatio);
        recorder.ShowExplainSpike(_preferences.Ai.Enabled && !CompactMode);
        recorder.ExplainSpikeRequested += async selection => await AskAi.ExplainSpikeAsync(selection);
        recorder.ReliabilityReader = ReliabilityReaderForFixture ??
                                     (_diagnosticMode ? null : new WindowsHistoryEventReader().ReadReliability);
        recorder.CaptureFolder = () => _preferences.AutoCapture.Folder ?? _preferenceStore.DefaultCaptureFolder;
        recorder.EventsSidebarChanged += (collapsed, ratio) => _preferences = _preferences with
        {
            HistoryEventsCollapsed = collapsed,
            HistoryEventsRatio = ratio
        };
        recorder.UpdateTrends(_resourceTrends.Snapshot(DateTimeOffset.UtcNow), ResourceTrendNotice);
        if (_preferences.HistoryTrendSevenDays) recorder.TrendRange.SelectedIndex = 1;
        recorder.TrendRangeChanged += sevenDays => _preferences = _preferences with { HistoryTrendSevenDays = sevenDays };
        if (!_diagnosticMode) recorder.TrendSourceChanged += RefreshResourceTrends;
        recorder.SaveStarted += write => ExportWrites.Add(write);
        recorder.SaveFinished += write => ExportWrites.Remove(write);
        recorder.RefreshRequested += (_, _) => UpdateFlightRecorder(recorder);
        recorder.Closed += (_, _) => _flightRecorder = null;
        _flightRecorder = recorder;
        recorder.Show();
        ConfigureBackgroundTrendSource(recorder);
    }

    internal void UpdateFlightRecorder(FlightRecorderWindow recorder)
    {
        var latest = Session.History.Samples;
        recorder.Update(latest, IncidentTimeline.CaptureChanges(latest, Session.UsageHistory),
            Session.Connections.Captures);
        RefreshResourceTrends();
    }
}
