using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;

namespace WinMon;

public partial class MainWindow
{
    private bool _serviceActionBusy;
    private bool _restoringActivityTab;

    private void InitializeServices()
    {
        ServiceView.FiltersChanged += () => _preferences = _preferences with
        {
            ServiceSortColumn = ServiceView.SortColumn,
            ServiceStatusFilter = ServiceView.StatusFilterIndex,
            ServiceIncludeWorkers = ServiceView.IncludeWorkers
        };
        ServiceView.PinsChanged += () => _preferences = _preferences with { PinnedServices = ServiceView.SavedPins };
        ServiceView.PinnedOnlyChanged += value => _preferences = _preferences with { ServicePinnedOnly = value };
        InitializeActivityToolbar();
        ProcessesTab.Checked += (_, _) => SelectActivityView();
        ServicesTab.Checked += (_, _) => SelectActivityView();
        UsageTab.Checked += (_, _) => SelectActivityView();
        ConnectionsTab.Checked += (_, _) => SelectActivityView();
        StartupAppsTab.Checked += (_, _) => SelectActivityView();
        StartupAppsView.RefreshRequested += RefreshStartupApps;
        StartupAppsView.StatusFilterChanged += index =>
            _preferences = _preferences with { StartupStatusFilter = index };
        StartupAppsView.ManageRequested += OpenStartupSettings;
        StartupAppsView.CopyRequested += CopyProcessDetails;
        StartupAppsView.PropertiesRequested += (name, details) =>
        {
            var target = StartupAppsView.SelectedPopOutTarget;
            Action? popOut = target is null ? null : () => OpenPopOutMonitor(target);
            new ServicePropertiesWindow(name, details, CopyProcessDetails, popOut) { Owner = this }.ShowDialog();
        };
        foreach (var tab in new[] { ProcessesTab, ServicesTab, UsageTab, ConnectionsTab, StartupAppsTab })
            tab.Click += (_, _) => SetActivityPanelCollapsed(false);
        ServiceView.ProcessRequested += process =>
        {
            // Use the existing process view for the selected PID, preserving the selected historical instant.
            ProcessesTab.IsChecked = true;
            RefreshPresentation();
            Processes.ShowProcess(process);
        };
        ServiceView.ActionRequested += RunServiceAction;
        ServiceView.CopyRequested += CopyProcessDetails;
        ServiceView.CaptureRuleRequested += async target =>
            await ShowSettingsAsync((true, target));
        ServiceView.PropertiesRequested += (name, details) =>
        {
            var service = ServiceView.SelectedService?.Service;
            var includeWorkers = ServiceView.IncludeWorkers;
            Action? popOut = service is null ? null : () =>
                OpenPopOutMonitor(new PopOutTarget(PopOutTargetKind.Service, service.Name, service.DisplayName,
                    service.Name, IncludeWorkers: includeWorkers));
            new ServicePropertiesWindow(name, details, CopyProcessDetails, popOut) { Owner = this }.ShowDialog();
        };
    }

    private void SelectActivityView()
    {
        _preferences = _preferences with
        {
            SelectedActivityTab = ServicesTab.IsChecked == true ? 1 :
            UsageTab.IsChecked == true ? 2 :
            ConnectionsTab.IsChecked == true ? 3 :
            StartupAppsTab.IsChecked == true ? 4 : 0
        };
        if (!_restoringActivityTab) SetActivityPanelCollapsed(false);
        UpdateActivityViewVisibility();
        UpdateActivityTopAvailability();
        ApplyActivitySearch();
        RefreshPresentation();
        if (StartupAppsTab.IsChecked == true) RefreshStartupApps();
    }

    private void UpdateActivityViewVisibility()
    {
        Processes.Visibility = ProcessesTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ServiceView.Visibility = ServicesTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UsageView.Visibility = UsageTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ConnectionView.Visibility = ConnectionsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        StartupAppsView.Visibility = StartupAppsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateProcessCountsVisibility();
        ServiceView.ServiceCounts.Visibility =
            ServicesTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UsageView.UsageCounts.Visibility = UsageTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ConnectionView.ConnectionCounts.Visibility =
            ConnectionsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void RestoreActivityTab()
    {
        _restoringActivityTab = true;
        try
        {
            var tab = _preferences.SelectedActivityTab switch
            {
                1 => ServicesTab,
                2 => UsageTab,
                3 => ConnectionsTab,
                4 => StartupAppsTab,
                _ => ProcessesTab
            };
            tab.IsChecked = true;
        }
        finally
        {
            _restoringActivityTab = false;
        }
    }

    private void RefreshServices()
    {
        // The compact strip hides the Services tab as well.
        if (ServicesTab.IsChecked != true || CompactMode) return;
        var frame = Session.Services.Find(SelectedSample);
        // A failed collection must not leave stale live metrics or actions on screen.
        if (SelectedSample is null && _samplingError is not null) frame = null;
        var (total, running) = CountServices(frame);
        UpdateActivityPair(ServiceView.ServiceCounts, ServiceView.ServiceTotalValue, ServiceView.ServiceRunningValue,
            total, running, Strings.ActivityTotal, Strings.ServiceRunning, ref _serviceCounts);
        var history = RecentServiceFrames(Session.Services.Frames, frame);
        ServiceView.Update(frame, history, SelectedSample is not null);
        if (SelectedSample is null && frame is { Available: true }) RefreshServiceStartup(frame);
    }

    private static readonly TimeSpan ServiceStartupInterval = TimeSpan.FromMinutes(1);
    private long? _serviceStartupReadAt;
    private bool _serviceStartupReading;

    /// <summary>Reads startup types off the UI thread when Services opens, then once a minute while it is shown.</summary>
    // Fire-and-forget from a refresh; expected failures are shown as unavailable.
    // ReSharper disable once AsyncVoidMethod
    private async void RefreshServiceStartup(ServiceFrame frame)
    {
        if (_serviceStartupReading || IsClosing || (_diagnosticMode && ServiceStartupReaderForFixture is null) ||
            _serviceStartupReadAt is { } read && Stopwatch.GetElapsedTime(read) < ServiceStartupInterval) return;
        _serviceStartupReading = true;
        IReadOnlyDictionary<string, ServiceStartup>? startup = null;
        try
        {
            var names = frame.Groups.SelectMany(group => group.Services).Select(service => service.Name).ToArray();
            var reader = ServiceStartupReaderForFixture ?? WindowsServiceStartup.Read;
            var token = Lifetime.Token;
            startup = await Task.Run(() => reader(names, token), token);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
            return;
        }
        catch (Win32Exception ex)
        {
            Trace.TraceWarning("Service startup types are unavailable: {0}", ex.Message);
        }
        finally
        {
            _serviceStartupReading = false;
            _serviceStartupReadAt = Stopwatch.GetTimestamp();
        }

        if (!IsClosing) ServiceView.UpdateStartup(startup);
    }

    private static ServiceFrame[] RecentServiceFrames(IReadOnlyList<ServiceFrame> frames, ServiceFrame? frame)
    {
        var count = 0;
        if (frame is not null)
            for (var i = frames.Count - 1; i >= 0; i--)
                if (ReferenceEquals(frames[i], frame))
                {
                    count = i + 1;
                    break;
                }

        // Retain older incidents without expanding the two-minute row graphs on every refresh.
        var first = Math.Max(0, count - ServiceHistory.Seconds - 1);
        if (frame is not null)
            while (first < count && CpuGraph.Moment(frame.Sample) - CpuGraph.Moment(frames[first].Sample) >
                   ServiceHistory.Seconds)
                first++;
        return frames.Skip(first).Take(count - first).ToArray();
    }

    private static (uint? Total, uint? Running) CountServices(ServiceFrame? frame)
    {
        if (frame?.Available != true) return (null, null);
        uint total = 0;
        uint running = 0;
        foreach (var group in frame.Groups)
        foreach (var service in group.Services)
        {
            total++;
            if (service.State == 4) running++;
        }

        return (total, running);
    }

    // Fire-and-forget from a menu command; expected failures are reported in the view.
    // ReSharper disable once AsyncVoidMethod
    private async void RunServiceAction(ServiceObservation service, ProcessUsage? host, string action)
    {
        if (_serviceActionBusy || IsClosing || SelectedSample is not null || _diagnosticMode) return;
        if (action != "start" && !MessageDialog.Confirm(this, Strings.Format(
                    action == "stop" ? Strings.ConfirmStopService : Strings.ConfirmRestartService, service.DisplayName),
                Strings.Services,
                action == "stop" ? Strings.StopService : Strings.RestartService)) return;
        if (IsClosing || SelectedSample is not null) return;
        _serviceActionBusy = true;
        var actionCancellation = Lifetime.Token;
        ServiceView.SetBusy(true);
        string? error = null;
        try
        {
            try
            {
                await Task.Run(() => ServiceActionOperations.ExecuteAsync(service.Name, action,
                    host?.ProcessId ?? 0, host?.CreationTicks ?? 0, actionCancellation), actionCancellation);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
            {
                // Keep the monitor unelevated. The narrowly scoped helper exits after one SCM operation.
                await RunElevatedServiceActionAsync(service.Name, host, action, actionCancellation);
            }
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
        {
            error = Strings.Format(Strings.ServiceActionFailed, ex.Message);
        }
        finally
        {
            _serviceActionBusy = false;
            if (!IsClosing) ServiceView.SetBusy(false, error);
            if (CloseAfterServiceAction) Close();
        }
    }

    private async Task RunElevatedServiceActionAsync(string serviceName, ProcessUsage? host, string action,
        CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--service-action");
        start.ArgumentList.Add(action);
        start.ArgumentList.Add(serviceName);
        start.ArgumentList.Add((host?.ProcessId ?? 0).ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add((host?.CreationTicks ?? 0).ToString(CultureInfo.InvariantCulture));
        using var helper = ServiceActionOperations.Start(start) ?? throw new Win32Exception(5);
        await helper.WaitForExitAsync(cancellationToken);
        if (helper.ExitCode != 0) throw new Win32Exception(helper.ExitCode);
    }
}
