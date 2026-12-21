using System.Windows;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon;

public partial class MainWindow
{
    private readonly List<PopOutMonitorWindow> _popOutMonitors = [];

    private void InitializePopOutMonitors()
    {
        Processes.PopOutRequested = (process, grouped, name) =>
            OpenPopOutMonitor(PopOutTarget.ForProcess(process, grouped, name));
        ConnectionView.PopOutRequested = (process, grouped, name) =>
            OpenPopOutMonitor(PopOutTarget.ForProcess(process, grouped, name));
        StartupAppsView.PopOutRequested = OpenPopOutMonitor;
        UsageView.PopOutRequested = app =>
            OpenPopOutMonitor(PopOutTarget.ForApp(app.Key, UsageText.DisplayName(app), app.Name));
        ServiceView.PopOutRequested = (service, includeWorkers) =>
            OpenPopOutMonitor(new PopOutTarget(PopOutTargetKind.Service, service.Name, service.DisplayName,
                service.Name, IncludeWorkers: includeWorkers));
    }

    private void OpenPopOutMonitor(PopOutTarget target)
    {
        if (IsClosing) return;
        foreach (var existing in _popOutMonitors)
        {
            if (existing.Target.Kind != target.Kind || existing.Target.Lifetime != target.Lifetime ||
                !StringComparer.OrdinalIgnoreCase.Equals(existing.Target.Key, target.Key)) continue;
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        var window = new PopOutMonitorWindow(target, _preferences.ChartPalette == "Colorblind");
        UpdatePopOutMonitor(window);
        window.Closed += (_, _) =>
        {
            _popOutMonitors.Remove(window);
            if (_popOutMonitors.Count == 0) Session.Recorded -= UpdatePopOutMonitors;
        };
        if (_popOutMonitors.Count == 0) Session.Recorded += UpdatePopOutMonitors;
        _popOutMonitors.Add(window);
        window.Show();
    }

    private void UpdatePopOutMonitors()
    {
        foreach (var window in _popOutMonitors)
            if (!window.Exited) UpdatePopOutMonitor(window);
    }

    private void UpdatePopOutMonitor(PopOutMonitorWindow window)
    {
        var samples = Session.History.Samples;
        var first = samples.Count;
        if (first == 0)
        {
            window.Refresh();
            return;
        }

        var latest = samples[^1];
        var after = window.LastMoment ?? (CpuGraph.Moment(latest) - 1800);
        while (first > 0 && CpuGraph.Moment(samples[first - 1]) > after) first--;
        if (first == samples.Count) return;
        // Keep exact alignment. The optional collector's most recent frame may describe a different observation.
        Dictionary<SampleKey, ProcessNetworkFrame?>? traffic = null;
        Dictionary<SampleKey, ServiceFrame>? services = null;
        if (first < samples.Count - 1)
        {
            traffic = [];
            foreach (var capture in Session.Connections.Captures)
                traffic[SampleKey.Of(capture.Sample)] = capture.Network;
            if (window.Target.Kind == PopOutTargetKind.Service)
            {
                services = [];
                foreach (var frame in Session.Services.Frames)
                    services[SampleKey.Of(frame.Sample)] = frame;
            }
        }
        for (var i = first; i < samples.Count; i++)
        {
            var sample = samples[i];
            var key = SampleKey.Of(sample);
            var full = i == samples.Count - 1 && Session.LatestFull is { } current && key.Matches(current)
                ? current : null;
            var service = window.Target.Kind != PopOutTargetKind.Service ? null
                : services is not null ? services.GetValueOrDefault(key) : Session.Services.Find(sample);
            var connection = Session.Connections.Latest;
            var network = traffic is not null ? traffic.GetValueOrDefault(key)
                : connection is not null && key.Matches(connection.Sample) ? connection.Network : null;
            window.Add(PopOutReading.Observe(window.Target, full ?? sample, full is not null, service, network));
            if (window.Exited) break;
        }

        window.Refresh();
    }

    private void ClosePopOutMonitors()
    {
        foreach (var window in _popOutMonitors.ToArray()) window.Close();
    }
}
