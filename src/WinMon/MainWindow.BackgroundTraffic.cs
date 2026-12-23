using System.Diagnostics;
using System.Windows;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;

namespace WinMon;

public partial class MainWindow
{
    // The collector saves every five minutes, so a minute between reads keeps the view current enough.
    private static readonly TimeSpan BackgroundTrafficInterval = TimeSpan.FromMinutes(1);
    private BackgroundTrafficFrame? _backgroundTraffic;
    private long? _backgroundTrafficReadAt;
    private bool _backgroundTrafficReading;

    private void InitializeBackgroundTraffic()
    {
        var view = ConnectionView.BackgroundTraffic;
        view.SettingsRequested += section =>
        {
            _lastSettingsSection = section;
            OnSettings(this, new RoutedEventArgs());
        };
        view.CanShowInUsage = process => CurrentUsageFrame().Apps.Any(app =>
            ProcessIdentityPolicy.Windows.Comparer.Equals(app.Key, ProcessIdentityPolicy.Windows.ExecutableKey(process)));
        view.UsageRequested += process =>
        {
            UsageTab.IsChecked = true;
            RefreshPresentation();
            UsageView.ShowApp(process);
        };
    }

    /// <summary>Shows recorded traffic instead of live connections; false when a live period or Capture is shown.</summary>
    private bool RefreshBackgroundTraffic()
    {
        var hours = _preferences.ConnectionBackgroundHours;
        if (hours == 0 || SelectedSample is not null || !NetworkSetupBroker.Supported) return false;
        if (_preferences.ActivityPanelCollapsed) return true;
        if (_backgroundTraffic?.Hours != hours)
        {
            _backgroundTraffic = new BackgroundTrafficFrame(hours);
            _backgroundTrafficReadAt = null;
        }

        ConnectionView.UpdateBackground(_backgroundTraffic);
        // Fixtures supply the recorded traffic, so diagnostics never read this computer's files.
        if ((!_diagnosticMode || BackgroundTrafficReaderForFixture is not null) && !_backgroundTrafficReading && !IsClosing &&
            (_backgroundTrafficReadAt is not { } at || Stopwatch.GetElapsedTime(at) >= BackgroundTrafficInterval))
            _ = ReadBackgroundTrafficAsync(hours);
        return true;
    }

    private async Task ReadBackgroundTrafficAsync(int hours)
    {
        _backgroundTrafficReading = true;
        _backgroundTrafficReadAt = Stopwatch.GetTimestamp();
        var token = Lifetime.Token;
        var names = new Dictionary<string, string>(ProcessIdentityPolicy.Windows.Comparer);
        foreach (var app in Session.Usage.Apps)
            if (app.ImagePath.Length > 0 && app.AppName.Length > 0) names[app.ImagePath] = app.AppName;
        BackgroundTrafficFrame frame;
        try
        {
            var read = BackgroundTrafficReaderForFixture;
            frame = await Task.Run(async () => read is not null
                ? new BackgroundTrafficFrame(hours, await read(hours, token).ConfigureAwait(false), Names: names)
                : new BackgroundTrafficFrame(hours,
                    await BackgroundAppTraffic.ReadAsync(hours, DateTimeOffset.UtcNow, token).ConfigureAwait(false),
                    BackgroundAppTraffic.FindRecordingIssue(), Names: names), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Background traffic could not be read: {0}", error);
            frame = new BackgroundTrafficFrame(hours, Failed: true);
        }
        finally
        {
            _backgroundTrafficReading = false;
        }

        if (IsClosing) return;
        // A period chosen during the read keeps its own frame, and the refresh below reads it next.
        if (_backgroundTraffic?.Hours == hours) _backgroundTraffic = frame;
        RefreshConnections();
    }
}
