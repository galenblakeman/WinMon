using System.Net;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    internal async Task CapturePopOutMonitorsAsync(string output, CancellationToken cancellationToken)
    {
        var fixture = new MainWindow(true) { Width = 860, Height = 680 };
        fixture.Loaded -= fixture.OnLoaded;
        var original = window.Preferences;
        try
        {
            SeedPopOutScenario(fixture);
            fixture.Show();
            fixture.RefreshPresentation();
            var primary = fixture.Processes.Rows.First(row => row.Visibility == Visibility.Visible);
            var selected = fixture.Session.LatestFull!.Processes.Single(process => process.ProcessId == 12000);
            fixture.Processes.SelectProcess(selected, false);
            fixture.Preferences = fixture.Preferences with { Ai = fixture.Preferences.Ai with { Enabled = false } };
            var more = fixture.Processes.ProcessActions.CreateMoreMenu()!;
            if (more.Items.OfType<MenuItem>().Any(item => Equals(item.Header, Strings.AskAi)))
                throw new InvalidOperationException("The Processes More menu showed Ask AI while it was disabled.");
            using var process = InvokeMonitor(more, PopOutTargetKind.Process);
            if (process.Window.Chart.VisibleMetrics != 29 ||
                process.Window.Target.Lifetime.ProcessId != 12000)
                throw new InvalidOperationException("The individual monitor did not show the selected lifetime.");
            if (process.Window.Chart.PopOutScales is not { Cpu: < 100, Gpu: < 100, IoBytesPerSecond: >= 400_000 })
                throw new InvalidOperationException("The individual monitor did not scale its chart from the target's readings.");
            if (process.Window.CpuThreads.Text != PopOutTarget.JoinDetails(Strings.Threads, "48") ||
                process.Window.CpuHandles.Text != PopOutTarget.JoinDetails(Strings.Handles, 1320.ToString("N0")) ||
                process.Window.GpuAdapterValue.Text != "Fixture Integrated GPU")
                throw new InvalidOperationException("The individual monitor did not show its CPU counts and GPU details.");
            var commitShare = Strings.Format(Strings.PercentOneDecimal, 0.3);
            var commitLimit = TableMetricText.Memory(75_376_676_045);
            if (process.Window.MemoryDetail.Text != Strings.Format(Strings.PopOutMemoryCommitShort, commitShare, commitLimit) ||
                !Equals(process.Window.MemoryDetail.ToolTip, Strings.Format(Strings.PopOutMemoryCommit, commitShare, commitLimit)) ||
                process.Window.MemoryDetail.TextWrapping != TextWrapping.NoWrap)
                throw new InvalidOperationException("The memory readout was not compact or lost its commit limit tooltip.");
            if (!process.Window.MemoryResident.IsVisible ||
                process.Window.MemoryResident.Text != PopOutTarget.JoinDetails(Strings.PopOutResidentMemory,
                    TableMetricText.Memory(1229UL * 1024 * 1024)))
                throw new InvalidOperationException("The individual monitor did not show the target's resident memory.");
            if (!process.Window.NetworkValue.Text.Contains('≈') || !process.Window.NetworkReceivePeak.Text.Contains('≈'))
                throw new InvalidOperationException("The individual monitor did not show approximate traffic and its peak.");
            if (process.Window.IoValue.Text != Strings.DiskTraceRead + " " + TableMetricText.IoRate(400_000) ||
                process.Window.IoWriteValue.Text != Strings.DiskTraceWrite + " " + TableMetricText.IoRate(100_000) ||
                process.Window.IoWritePeak.Text != Strings.Format(Strings.GaugePeakValue,
                    Strings.DiskTraceWrite + " " + TableMetricText.IoRate(100_000)))
                throw new InvalidOperationException("The individual monitor did not show independent process I/O rates.");
            var shortPeak = process.Window.CpuPeak.Text;
            process.Window.TenMinutes.IsChecked = true;
            if (process.Window.CpuPeak.Text == shortPeak)
                throw new InvalidOperationException("The selected chart range did not change the process peak.");
            process.Window.TwoMinutes.IsChecked = true;
            using (var duplicate = OpenProcess(primary, PopOutTargetKind.Process))
            {
                if (duplicate.Window != process.Window)
                    throw new InvalidOperationException("Reopening the process should activate its existing monitor.");
                duplicate.LeaveOpen = true;
            }
            process.Window.Topmost = true;
            await CaptureWindowContentAsync(process.Window, Path.Combine(output, "pop-out-process.png"),
                cancellationToken);
            process.Window.Topmost = false;

            fixture.Processes.GroupedChip.IsChecked = true;
            fixture.RefreshPresentation();
            using var app = OpenProcess(fixture.Processes.Rows.First(row => row.Visibility == Visibility.Visible),
                PopOutTargetKind.App);
            app.Window.Width = app.Window.MinWidth;
            app.Window.Height = app.Window.MinHeight;
            app.Window.TenMinutes.IsChecked = true;
            if (!app.Window.TargetDetails.Text.Contains(Strings.Format(Strings.PopOutProcessCount, 2),
                    StringComparison.Ordinal))
                throw new InvalidOperationException("The app monitor did not combine both executable members.");
            if (app.Window.MemoryResident.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("The app monitor incorrectly summed shared resident memory.");
            if (app.Window.CpuThreads.Text != PopOutTarget.JoinDetails(Strings.Threads, "60") ||
                app.Window.CpuHandles.Text != PopOutTarget.JoinDetails(Strings.Handles, 1540.ToString("N0")) ||
                app.Window.GpuAdapterValue.Text != "Fixture GeForce RTX 4070")
                throw new InvalidOperationException("The app monitor did not show its summed CPU counts and busiest adapter.");
            var usageFrame = fixture.CurrentUsageFrame();
            var usageApp = usageFrame.Apps.Single(item => item.Key == app.Window.Target.Key);
            fixture.UsageTab.IsChecked = true;
            fixture.RefreshPresentation();
            fixture.UsageView.Rows.SelectedItem = fixture.UsageView.Rows.Items.OfType<UsageDisplayRow>()
                .Single(row => row.App?.Key == usageApp.Key);
            using (var fromUsage = InvokeMonitor(fixture.UsageView.CreateMoreMenu()!,
                       PopOutTargetKind.App))
            {
                if (fromUsage.Window != app.Window)
                    throw new InvalidOperationException("Usage and Grouped Processes must open the same monitor.");
                fromUsage.LeaveOpen = true;
            }
            fixture.ConnectionsTab.IsChecked = true;
            fixture.RefreshPresentation();
            var endpoint = new NetworkConnection(selected.ProcessId, selected.CreationTicks,
                TransportProtocol.Tcp, new IPEndPoint(IPAddress.Loopback, 8080),
                new IPEndPoint(IPAddress.Parse("203.0.113.1"), 443), TcpState.Established);
            fixture.ConnectionView.Update(new NetworkConnectionsFrame([endpoint],
                NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success),
                fixture.Session.LatestFull!.Processes, false);
            fixture.ConnectionView.Rows.SelectedItem = fixture.ConnectionView.DisplayedRows.Single();
            using (var fromConnections = InvokeMonitor(fixture.ConnectionView.CreateMoreMenu()!,
                       PopOutTargetKind.App))
            {
                if (fromConnections.Window != app.Window)
                    throw new InvalidOperationException("Connections did not reuse the executable monitor.");
                fromConnections.LeaveOpen = true;
            }
            fixture.StartupAppsTab.IsChecked = true;
            fixture.RefreshPresentation();
            fixture.StartupAppsView.Update([new StartupEntry("Browser", WindowsStartupSource.UserRun,
                @"""C:\Apps\browser.exe"" --minimized", "Run")], true);
            using (var fromStartup = InvokeMonitor(fixture.StartupAppsView.CreateMoreMenu(), PopOutTargetKind.App))
            {
                if (fromStartup.Window != app.Window)
                    throw new InvalidOperationException("Startup Apps did not reuse the executable monitor.");
                fromStartup.LeaveOpen = true;
            }
            var properties = new ServicePropertiesWindow("Browser", "Browser details", _ => { }, () => { })
                { Owner = fixture };
            properties.Show();
            try
            {
                await CaptureVisualAsync(properties, Path.Combine(output, "pop-out-properties.png"), 1,
                    cancellationToken);
            }
            finally
            {
                properties.Close();
            }
            window.Preferences = original with { Theme = "Light" };
            window.ApplyTheme();
            app.Window.TwoMinutes.IsChecked = true;
            await CaptureWindowContentAsync(app.Window, Path.Combine(output, "pop-out-app.png"), cancellationToken);

            fixture.ServicesTab.IsChecked = true;
            var serviceRow = fixture.ServiceView.Rows.Items.OfType<ServiceDisplayRow>()
                .Single(row => row.Service?.Name == "BuildAgent");
            fixture.ServiceView.Rows.SelectedItem = serviceRow;
            using var service = InvokeMonitor(fixture.ServiceView.CreateMoreMenu()!,
                PopOutTargetKind.Service);
            service.Window.PauseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (service.Window.Chart.VisibleMetrics == 0 || service.Window.ReviewTime.Text.Length == 0)
                throw new InvalidOperationException("The service monitor did not show attributed, pausable history.");
            await CaptureWindowContentAsync(service.Window, Path.Combine(output, "pop-out-service.png"),
                cancellationToken);
            VerifyPausedPopOutKeepsPeaks(fixture, service.Window);
            var sharedGroup = fixture.Session.Services.Frames[^1].Groups.Single(group => group.Shared);
            fixture.ServiceView.ExpandGroup(sharedGroup.Key);
            var sharedRow = fixture.ServiceView.Rows.Items.OfType<ServiceDisplayRow>()
                .Single(row => row.Service?.Name == "wuauserv");
            using var shared = InvokeMonitor(fixture.ServiceView.CreateServiceMenu(sharedRow)!,
                PopOutTargetKind.Service);
            if (shared.Window.Chart.VisibleMetrics != 0 ||
                !shared.Window.TargetDetails.Text.Contains(Strings.PopOutSharedHost, StringComparison.Ordinal))
                throw new InvalidOperationException("A shared host was reported as individual service utilization.");
            await CaptureWindowContentAsync(shared.Window, Path.Combine(output, "pop-out-service-shared.png"),
                cancellationToken);

            fixture.ProcessesTab.IsChecked = true;
            fixture.Processes.IndividualChip.IsChecked = true;
            fixture.Processes.SelectProcess(selected, false);
            fixture.Preferences = fixture.Preferences with { Ai = fixture.Preferences.Ai with { Enabled = true } };
            var askAi = fixture.Processes.ProcessActions.CreateMoreMenu()!.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, Strings.AskAi));
            askAi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await fixture.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background,
                cancellationToken);
            if (!askAi.IsEnabled || fixture.AskAiContent.Content is not AskAiPanel panel ||
                panel.Prompt.SelectedText != "browser.exe")
                throw new InvalidOperationException("The Processes More menu did not prefill Ask AI for the selection.");
        }
        finally
        {
            window.Preferences = original;
            window.ApplyTheme();
            fixture.Closing -= fixture.OnClosing;
            fixture.Close();
        }
    }

    private static void VerifyPausedPopOutKeepsPeaks(MainWindow fixture, PopOutMonitorWindow monitor)
    {
        var peak = monitor.CpuPeak.Text;
        var current = monitor.CpuValue.Text;
        var timestamp = fixture.Session.LatestFull!.Timestamp.AddMinutes(31);
        var sample = new MonitorSample(timestamp, 80, [], 0);
        monitor.Add(new PopOutReading(sample, ProcessCount: 1));
        monitor.Refresh();
        if (monitor.CpuPeak.Text != peak || monitor.CpuValue.Text == current)
            throw new InvalidOperationException("Holding the chart did not preserve its peak alongside the live reading.");
        monitor.TenMinutes.IsChecked = true;
        if (monitor.CpuPeak.Text == peak)
            throw new InvalidOperationException("The paused chart lost the earlier peak after live history rolled.");
        monitor.PauseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (monitor.CpuPeak.Text != Strings.Format(Strings.GaugePeakValue, monitor.CpuValue.Text))
            throw new InvalidOperationException("Resuming did not restore peaks from the live range.");
    }

    private static void SeedPopOutScenario(MainWindow fixture)
    {
        var tree = new ServiceTree();
        var now = DateTimeOffset.UtcNow;
        var catalog = new ServiceCatalog(long.MaxValue,
        [
            new("BuildAgent", "Build Agent", 4, 6240, 1),
            new("wuauserv", "Windows Update", 4, 4820, 1),
            new("BITS", "Background Intelligent Transfer Service", 4, 4820, 1)
        ]);
        for (var i = -1; i < 90; i++)
        {
            var load = i < 0 ? 65 : 7 + 19 * Math.Exp(-Math.Pow((i - 67) / 10d, 2));
            var browser = ServicesScenarioProcess(12000, 20, 0, "browser.exe", load, 1229) with
            {
                AppName = "Browser", ImagePath = @"C:\Apps\browser.exe", HasAppWindow = true,
                ThreadCount = 48, HandleCount = 1320,
                PrivateBytes = 219_886_387, GpuPercent = load / 2,
                GpuId = "gpu0", GpuEngine = "3D",
                IoBytesPerSecond = i >= 85 ? 500_000 : load * 72_000,
                ReadIoBytesPerSecond = i >= 85 ? 400_000 : load * 70_000,
                WriteIoBytesPerSecond = i >= 85 ? 100_000 : load * 2_000
            };
            var helper = browser with
            {
                ProcessId = 12001, CreationTicks = 21, CpuPercent = load / 3, WorkingSetBytes = 750_000_000,
                PrivateBytes = 730_000_000, HasAppWindow = false, ThreadCount = 12, HandleCount = 220, GpuPercent = load,
                GpuId = "gpu1", GpuEngine = "Copy"
            };
            var agent = ServicesScenarioProcess(6240, 50, 0, "build-agent.exe", load / 2, 640) with
            {
                ThreadCount = 18, HandleCount = 288
            };
            var shared = ServicesScenarioProcess(4820, 60, 0, "svchost.exe", 1, 128);
            var timestamp = i < 0 ? now.AddMinutes(-6) : now.AddSeconds(i - 89);
            var sample = new MonitorSample(timestamp, 45, [browser, helper, agent, shared], 0)
            {
                Resources = new ResourceSample
                {
                    CommitLimitBytes = 75_376_676_045, GpuId = "gpu0", GpuName = "Fixture Integrated GPU",
                    GpuThermals = [new("gpu1", "Fixture GeForce RTX 4070", null, null, null, null, null)]
                }
            };
            var network = new ProcessNetworkFrame(i, 1, ProcessNetworkQuality.Incomplete,
                [new(12000, 20, 0, 0, 150_000 * load, 10_000), new(12001, 21, 0, 0, 100_000, 20_000)]);
            fixture.Session.Record(sample, sample, tree.Capture(sample, catalog), network: network);
        }
    }

    private static PopOutSmokeWindow OpenProcess(ProcessRow row, PopOutTargetKind kind)
    {
        if (!row.PrepareProcessMenu()) throw new InvalidOperationException("The process menu is unavailable.");
        return InvokeMonitor(row.ContextMenu, kind);
    }

    private static PopOutSmokeWindow InvokeMonitor(ContextMenu menu, PopOutTargetKind kind)
    {
        var item = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Strings.PopOutMonitor));
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var monitor = Application.Current.Windows.OfType<PopOutMonitorWindow>().Last(window => window.Target.Kind == kind);
        if (monitor.Chart.ChartType != ResourceChartType.SmallMultiples)
            throw new InvalidOperationException("The pop-out chart did not use Small multiples.");
        monitor.UpdateLayout();
        return new(monitor);
    }

    private sealed class PopOutSmokeWindow(PopOutMonitorWindow monitor) : IDisposable
    {
        internal PopOutMonitorWindow Window { get; } = monitor;
        internal bool LeaveOpen { get; set; }

        public void Dispose()
        {
            if (!LeaveOpen) Window.Close();
        }
    }
}
