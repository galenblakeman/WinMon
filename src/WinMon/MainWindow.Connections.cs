using System.Windows;
using System.Windows.Automation;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon;

public partial class MainWindow
{
    // Diagnostic fixtures supply endpoint/traffic observations without native sampling.
    private NetworkConnectionsFrame? _connections;
    private (uint? Total, uint? Secondary)? _connectionCounts;

    private static ConnectionListSettings ConnectionSettings(MonitorPreferences preferences)
    {
        return new ConnectionListSettings(preferences.TopProcessCount,
            (ConnectionSort)preferences.ConnectionSortColumn,
            preferences.ConnectionAppsOnly, preferences.ConnectionPinnedOnly,
            preferences.ConnectionTrafficSeconds, preferences.ConnectionBackgroundHours);
    }

    private void InitializeConnections()
    {
        InitializeBackgroundTraffic();
        ConnectionView.TrafficSettingsRequested += () =>
        {
            _lastSettingsSection = SettingsSection.ProcessTraffic;
            OnSettings(this, new RoutedEventArgs());
        };
        ConnectionView.TrafficSetupDismissRequested += () =>
        {
            _preferences = _preferences with { TrafficSetupBannerDismissed = true };
            RefreshConnections();
        };
        ConnectionView.CanShowInProcesses = process =>
            (SelectedSample ?? Session.LatestFull)?.Processes.Any(current => current.Identity == process.Identity) ==
            true;
        ConnectionView.SettingsChanged += settings =>
        {
            _preferences = _preferences with
            {
                ConnectionSortColumn = (int)settings.Sort,
                ConnectionAppsOnly = settings.AppsOnly, ConnectionPinnedOnly = settings.PinnedOnly,
                ConnectionTrafficSeconds = settings.TrafficSeconds,
                ConnectionBackgroundHours = settings.BackgroundHours
            };
            RefreshConnections();
        };
        ConnectionView.CopyRequested += details => CopyProcessDetails(ConnectionDetailsAtMoment(details));
        ConnectionView.CopyHistoryRequested += CopyProcessDetails;
        ConnectionView.PropertiesRequested += (name, details) =>
        {
            var row = ConnectionView.SelectedConnection;
            var process = row?.Process;
            var grouped = row?.Key.StartsWith("image:", StringComparison.OrdinalIgnoreCase) == true;
            Action? popOut = process is not { ProcessId: > 0 } ? null : () =>
                OpenPopOutMonitor(PopOutTarget.ForProcess(process, grouped, name));
            new ServicePropertiesWindow(name, ConnectionDetailsAtMoment(details), CopyProcessDetails, popOut)
                { Owner = this }.ShowDialog();
        };
        ConnectionView.PinsChanged +=
            () => _preferences = _preferences with { PinnedConnections = ConnectionView.SavedPins };
        ConnectionView.GroupRequested += members =>
        {
            var owner = (SelectedSample ?? Session.LatestFull)?.Processes.FirstOrDefault(p =>
                members.Any(member => member.Identity == p.Identity));
            if (owner is null) return;
            ProcessesTab.IsChecked = true;
            RefreshPresentation();
            if (owner.ImagePath.Length > 0) Processes.ShowGroup(owner);
            else Processes.ShowProcess(owner);
            RefreshPresentation();
        };
    }

    private string ConnectionDetailsAtMoment(string details)
    {
        return SelectedSample is { } selected
            ? $"{selected.Timestamp.ToLocalTime():G}\n{Strings.ConnectionsHistoryNote}\n\n{details}"
            : details;
    }

    private void RefreshConnections()
    {
        if (ConnectionsTab.IsChecked != true || CompactMode) return;
        if (RefreshBackgroundTraffic()) return;
        var (capture, frame, owners, network, networkEnabled) = ConnectionReadings();
        UpdateConnectionEndpointCounts(frame);
        var end = _diagnosticMode && SelectedSample is null && Session.LatestFull is { } latest
            ? new ConnectionCapture(latest, frame, owners, network)
            : capture;
        var history = networkEnabled && end is not null
            ? Before(Session.Connections.Captures, CpuGraph.Moment(end.Sample))
            : [];
        var totals = networkEnabled
            ? ConnectionTrafficTotals.Build(history, end, _preferences.ConnectionTrafficSeconds)
            : null;
        UpdateConnectionTrafficStatus(frame, networkEnabled, totals);
        if (!_preferences.ActivityPanelCollapsed)
            ConnectionView.Update(frame, owners, SelectedSample is not null, network, networkEnabled,
                history, end, totals, SelectedCapture()?.Fired.Process, _preferences.TrafficSetupBannerDismissed);
    }

    // Live views end at the newest capture, so the retained list is usually used as it is rather than copied.
    private static IReadOnlyList<ConnectionCapture> Before(IReadOnlyList<ConnectionCapture> captures, double end)
    {
        return captures.All(past => CpuGraph.Moment(past.Sample) <= end)
            ? captures
            : captures.Where(past => CpuGraph.Moment(past.Sample) <= end).ToArray();
    }

    internal (ConnectionCapture? Capture, NetworkConnectionsFrame? Frame, IReadOnlyList<ProcessUsage> Owners,
        ProcessNetworkFrame? Network, bool NetworkEnabled) ConnectionReadings(bool live = false)
    {
        var selected = live ? null : SelectedSample;
        var capture = selected is not null ? Session.Connections.Find(selected) :
            _samplingError == SamplingError.ReadingsUnavailable ? null : Session.Connections.Latest;
        if (_diagnosticMode && selected is null)
            return (capture, _connections, Session.LatestFull?.Processes ?? [], _networkForFixture,
                _networkForFixture is not null);

        var network = capture?.Network;
        var networkEnabled = selected is not null
            ? network is not null
            : _preferences.ProcessNetworkMonitoringEnabled && NetworkSetupBroker.Supported;
        return (capture, capture?.Connections, capture?.Owners ?? [], network, networkEnabled);
    }

    private void UpdateConnectionEndpointCounts(NetworkConnectionsFrame? frame)
    {
        UpdateActivityPair(ConnectionView.ConnectionCounts, ConnectionView.ConnectionTcpValue,
            ConnectionView.ConnectionUdpValue,
            frame?.Available == true ? (uint)frame.Connections.Count(c => c.Protocol == TransportProtocol.Tcp) : null,
            frame?.Available == true ? (uint)frame.Connections.Count(c => c.Protocol == TransportProtocol.Udp) : null,
            "TCP", "UDP", ref _connectionCounts);
    }

    private void UpdateConnectionTrafficStatus(NetworkConnectionsFrame? frame, bool networkEnabled,
        ConnectionTrafficTotals? totals)
    {
        ConnectionView.ConnectionVolumeValue.Text = networkEnabled ? ConnectionVolumeText(totals) : "";
        var details = $"TCP: {ExactCount(_connectionCounts?.Total)}\nUDP: {ExactCount(_connectionCounts?.Secondary)}";
        if (networkEnabled)
            details += $"\n{Strings.ConnectionsNetworkOwnerTotals}\n{Strings.ConnectionsRateTiming}";
        if (frame?.PartiallyAvailable == true) details = $"{Strings.ConnectionsPartial}\n{details}";
        if (SelectedSample is not null && frame is null)
            details = $"{Strings.ConnectionsHistoryUnavailable}\n{details}";
        if (networkEnabled)
            details +=
                $"\n{(_preferences.ConnectionTrafficSeconds == 0 ? Strings.ConnectionsSinceStart : Strings.Format(Strings.GaugePeakWindowMinutes, _preferences.ConnectionTrafficSeconds / 60))}" +
                $"\n{ConnectionView.ConnectionVolumeValue.Text.Trim()}\n{ConnectionsView.TrafficDetails(totals)}";
        ConnectionView.ConnectionCounts.ToolTip = details;
        AutomationProperties.SetName(ConnectionView.ConnectionCounts, details);
    }

    private static string ConnectionVolumeText(ConnectionTrafficTotals? totals)
    {
        var sum = totals?.Sum() ?? (0L, 0L);
        var prefix = totals?.Incomplete == true ? "≈ " : "";
        return $"  ·  {Strings.History}: " +
               $"↓ {(totals?.Available == true ? prefix + UsageText.Bytes(sum.Received) : Strings.MissingReading)} | " +
               $"↑ {(totals?.Available == true ? prefix + UsageText.Bytes(sum.Sent) : Strings.MissingReading)}";
    }
}
