// Exact stored layout values require exact comparison.
// ReSharper disable CompareOfFloatsByEqualityOperator

using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    private static void SeedAutoCaptureScenario(MainWindow fixture)
    {
        fixture.RefreshVisiblePresentation();
        if (!Equals(fixture.CapturesButton.Content, Strings.AutoCaptureShort) ||
            AutomationProperties.GetName(fixture.CapturesButton) != Strings.AutoCaptureNone)
            throw new InvalidOperationException(
                "The empty captures button needs a short label and full description.");
        var anchor = DateTimeOffset.Now.AddSeconds(-120);
        for (var i = 0; i < 120; i++)
        {
            var cpuSpike = i is >= 30 and < 42;
            // Leave the disk incident's follow-up open so the shutdown path must finish it.
            var diskSpike = i >= 111;
            ProcessUsage[] processes =
            [
                new(12000, 1, "chrome", cpuSpike ? 60 + i % 3 : 6, 900_000_000, 400_000)
                {
                    AppName = "Google Chrome", ImagePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe"
                },
                new(15288, 2, "node", cpuSpike ? 30 : 2, 300_000_000, 100_000) { ImagePath = @"C:\Tools\node.exe" },
                new(4120, 3, "MsMpEng", 2, 280_000_000, diskSpike ? 40_000_000 : 1_000_000)
                    { AppName = "Antimalware Service Executable" }
            ];
            var full = new MonitorSample(anchor.AddSeconds(i), processes.Sum(p => p.CpuPercent) + 4, processes, 0,
                MonotonicTimestamp: Stopwatch.Frequency * (i + 1))
            {
                IntervalSeconds = 1, IntervalCpuTicks = Environment.ProcessorCount * TimeSpan.TicksPerSecond,
                Resources = new ResourceSample
                {
                    UsedMemoryBytes = 21_000_000_000, TotalMemoryBytes = 32UL * 1073741824, DiskName = "C:",
                    DiskActivePercent = diskSpike ? 97 + i % 3 : 6, DiskBytesPerSecond = diskSpike ? 180e6 : 9e6,
                    GpuPercent = 11, GpuEngine = "3D", GpuId = "illustrative"
                }
            };
            fixture.Session.Record(ProcessRetention.Compact(full), full);
            fixture.ObserveForCaptures(full);
        }
    }

    private static async Task<IReadOnlyList<string>> VerifyAutoCaptureReportsAsync(
        IReadOnlyList<MainWindow.CaptureMarker> markers, string reports, CancellationToken cancellationToken)
    {
        if (markers.Count != 2 || markers[0].Fired.Rule.Metric != CaptureMetric.Cpu ||
            markers[1].Fired.Rule.Metric != CaptureMetric.PrimaryDisk)
            throw new InvalidOperationException("Expected one CPU and one disk capture, in order.");
        for (var wait = 0; wait < 100 && markers.Any(m => m.ReportPath is null && !m.WriteFailed); wait++)
            await Task.Delay(50, cancellationToken);
        var files = CaptureReports.Find(reports);
        if (files.Count != 2 || markers.Any(m => m.ReportPath is null))
            throw new InvalidOperationException("Both reports must be written and found by the pruning rules.");
        var diskReport = await File.ReadAllTextAsync(markers[1].ReportPath!, cancellationToken);
        if (!diskReport.StartsWith(CaptureReports.FirstLine(markers[1].ReportId), StringComparison.Ordinal) ||
            !diskReport.Contains(Strings.AutoCaptureIoDisclaimer, StringComparison.Ordinal))
            throw new InvalidOperationException("The disk report needs its first line and attribution disclaimer.");

        return files;
    }

    private async Task CaptureAutoCaptureToolbarAsync(MainWindow fixture, string output,
        CancellationToken cancellationToken)
    {
        fixture.Show();
        fixture.RefreshVisiblePresentation();
        if (!Equals(fixture.CapturesButton.Content, Strings.Format(Strings.AutoCaptureShortCount, 2)) ||
            AutomationProperties.GetName(fixture.CapturesButton) != Strings.Format(Strings.AutoCaptureCount, 2))
            throw new InvalidOperationException("The captures button needs its count and full description.");
        fixture.Width = fixture.MinWidth;
        fixture.UpdateLayout();
        VerifyAutoCaptureScenarioToolbar(fixture);
        if (fixture.ChartTypeSelector.ActualWidth != 150)
            throw new InvalidOperationException("The chart type selector must stay narrow.");
        if (fixture.ResourceHeader.ActualHeight > 44)
            throw new InvalidOperationException("The English chart toolbar must stay on one row at minimum width.");
        await CaptureGalleryVisualAsync((FrameworkElement)fixture.Content,
            Path.Combine(output, "captures-toolbar-narrow.png"), 1, cancellationToken);
        var previousCulture = Strings.Culture;
        try
        {
            Strings.SetCulture(CultureInfo.GetCultureInfo("de"));
            fixture.RefreshVisiblePresentation();
            fixture.UpdateLayout();
            VerifyAutoCaptureScenarioToolbar(fixture);
            await CaptureGalleryVisualAsync((FrameworkElement)fixture.Content,
                Path.Combine(output, "captures-toolbar-german-narrow.png"), 1, cancellationToken);
        }
        finally
        {
            Strings.SetCulture(previousCulture);
            fixture.RefreshVisiblePresentation();
        }
    }

    private async Task CaptureAutoCaptureMarkersAsync(MainWindow fixture,
        IReadOnlyList<MainWindow.CaptureMarker> markers, string output,
        CancellationToken cancellationToken)
    {
        fixture.Width = 1200;
        fixture.UpdateLayout();
        var graph = fixture.OverallGraph;
        var plot = graph.PlotBounds;
        var end = CpuGraph.Moment(fixture.Session.History.Samples[^1]);
        var x = plot.Right - (end - markers[0].FiredKey.Moment) / MonitorPreferences.ShortRangeSeconds * plot.Width;
        if (graph.MarkerAt(new Point(x, 2))?.Tag != markers[0])
            throw new InvalidOperationException("The CPU marker must be hit-testable at the chart's top edge.");
        if (!graph.Markers.Select(m => m.BrushKey).SequenceEqual(["CpuAccent", "DiskAccent"]))
            throw new InvalidOperationException("Markers must use their resource colors.");
        await CaptureGalleryWindowAsync(fixture, Path.Combine(output, "captures-live.png"), cancellationToken);

        fixture.OpenCapture(markers[0]);
        if (fixture.SelectedSample is not { } selected || !markers[0].Peak.Matches(selected) ||
            fixture.CaptureBanner.Visibility != Visibility.Visible || !fixture.OpenReportButton.IsEnabled)
            throw new InvalidOperationException(
                "Opening a capture must select its exact peak and show the banner with Open report.");
        foreach (var theme in new[] { "Dark", "Light" })
        {
            fixture.Preferences = fixture.Preferences with { Theme = theme };
            fixture.ApplyTheme();
            fixture.RefreshVisiblePresentation();
            await CaptureGalleryWindowAsync(fixture,
                Path.Combine(output, $"capture-card-{theme.ToLowerInvariant()}.png"), cancellationToken);
        }
    }

    private async Task<Dictionary<string, double>> CaptureAutoCaptureSettingsAsync(MainWindow fixture, string reports,
        string output, CancellationToken cancellationToken)
    {
        var menu = fixture.CreateCapturesMenu();
        if (menu.Items.Count != 6)
            throw new InvalidOperationException(
                "The captures menu needs header, 2 captures, separator and 2 links.");

        var overflow = new Dictionary<string, double>();
        SettingsSection? openedSection = null;
        _ = fixture.Dispatcher.BeginInvoke(() =>
        {
            var dialog = fixture.OwnedWindows.OfType<SettingsWindow>().Single();
            openedSection = dialog.Section;
            dialog.Close();
        });
        ((MenuItem)menu.Items[menu.Items.Count - 1]).RaiseEvent(
            new RoutedEventArgs(MenuItem.ClickEvent));
        if (openedSection != SettingsSection.AutomaticCaptures)
            throw new InvalidOperationException("The captures menu must open Automatic captures settings.");

        VerifyProcessCaptureRuleShortcut(fixture);
        foreach (var theme in new[] { "Dark", "Light" })
            await CaptureAutoCaptureSettingsThemeAsync(fixture, reports, output, theme, overflow, cancellationToken);
        await CaptureNarrowGermanAlertSettingsAsync(fixture, reports, output, cancellationToken);
        await CaptureAlertsMenuAsync(output, cancellationToken);
        await CaptureFrozenAppAsync(output, cancellationToken);
        return overflow;
    }

    private static AutoCapturePreferences ExampleAlerts(AutoCapturePreferences preferences)
    {
        return preferences with
        {
            Rules = [.. preferences.Rules.Select(rule =>
                rule.Metric == CaptureMetric.Memory ? rule with { Enabled = true, AlertOnly = true } : rule)],
            NotResponding = CaptureRuleSetting.NotResponding with { Enabled = true },
            Alerts =
            [
                new AlertSetting(AlertCondition.PrimaryDiskSpace, true, 5) { FreeGiB = 20 },
                new AlertSetting(AlertCondition.SecondaryDiskSpace, false, 30),
                new AlertSetting(AlertCondition.ApplicationExited, true, 5) { Target = "renderer.exe" },
                new AlertSetting(AlertCondition.ServiceStopped, true, 10) { Target = "Spooler" }
            ]
        };
    }

    private async Task CaptureNarrowGermanAlertSettingsAsync(MainWindow fixture, string reports, string output,
        CancellationToken cancellationToken)
    {
        var previousCulture = Strings.Culture;
        SettingsWindow? settings = null;
        try
        {
            Strings.SetCulture(CultureInfo.GetCultureInfo("de"));
            settings = new SettingsWindow(fixture.Preferences with
                { AutoCapture = ExampleAlerts(fixture.Preferences.AutoCapture).Normalized() }, captureFolder: reports)
            {
                Owner = fixture, GetGpuSample = () => new ResourceSample { GpuName = "Example GPU" }
            };
            settings.Show();
            settings.Width = settings.MinWidth;
            settings.ShowSection(SettingsSection.AutomaticCaptures);
            var captures = settings.AutoCapture;
            foreach (var (tab, name) in new[]
                         { (captures.BuiltInTab, "built-in"), (captures.TargetsTab, "targets"), (captures.AlertsTab, "alerts") })
            {
                captures.CaptureTabs.SelectedItem = tab;
                settings.UpdateLayout();
                await CaptureGalleryWindowAsync(settings,
                    Path.Combine(output, $"settings-capture-{name}-german-narrow.png"), cancellationToken);
            }
        }
        finally
        {
            settings?.Close();
            Strings.SetCulture(previousCulture);
            fixture.RefreshVisiblePresentation();
        }
    }

    /// <summary>Raise real alerts in their own window, check that nothing is saved, and render the menu that lists them.</summary>
    private static async Task CaptureAlertsMenuAsync(string output, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(output, "alert-reports");
        var window = new MainWindow(true) { Width = 1000, Height = 840 };
        window.Loaded -= window.OnLoaded;
        window.Preferences = window.Preferences with
        {
            AutoCapture = ExampleAlerts(new AutoCapturePreferences { Enabled = true, Folder = folder }).Normalized()
        };
        try
        {
            var anchor = DateTimeOffset.Now.AddSeconds(-40);
            for (var i = 0; i < 40; i++)
            {
                ProcessUsage[] processes = i < 20
                    ? [new(4120, 3, "renderer", 2, 280_000_000, 0), new(4, 1, "System", 1, 1_000_000, 0)]
                    : [new(4, 1, "System", 1, 1_000_000, 0)];
                var full = new MonitorSample(anchor.AddSeconds(i), 12, processes, 0,
                    MonotonicTimestamp: Stopwatch.Frequency * (i + 1))
                {
                    IntervalSeconds = 1, IntervalCpuTicks = Environment.ProcessorCount * TimeSpan.TicksPerSecond,
                    Resources = new ResourceSample
                    {
                        UsedMemoryBytes = 21_000_000_000, TotalMemoryBytes = 32UL * 1_073_741_824, DiskName = "C:",
                        DiskFreeBytes = (i < 10 ? 30UL : 18UL) * 1_073_741_824, DiskTotalBytes = 512UL * 1_073_741_824
                    }
                };
                window.Session.Record(full, full);
                window.ObserveForCaptures(full);
            }

            if (window.RecentAlerts.Count != 2 || window.CaptureMarkers.Count != 0 || Directory.Exists(folder))
                throw new InvalidOperationException("Low space and an app exit must alert once each and save nothing.");
            window.Show();
            var gallery = new WindowDiagnostics(window);
            foreach (var theme in new[] { "Dark", "Light" })
            {
                window.Preferences = window.Preferences with { Theme = theme };
                window.ApplyTheme();
                window.RefreshVisiblePresentation();
                var menu = window.CreateCapturesMenu();
                menu.PlacementTarget = window.CapturesButton;
                menu.Placement = PlacementMode.Bottom;
                try
                {
                    menu.IsOpen = true;
                    await gallery.CaptureGalleryVisualAsync(menu,
                        Path.Combine(output, $"alerts-menu-{theme.ToLowerInvariant()}.png"), 1, cancellationToken);
                }
                finally
                {
                    menu.IsOpen = false;
                }
            }
        }
        finally
        {
            window.CloseForFixture();
        }
    }

    /// <summary>Freeze one app in sample data, check its capture and report, and render the row and marker.</summary>
    private static async Task CaptureFrozenAppAsync(string output, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(output, "frozen-reports");
        var window = new MainWindow(true) { Width = 1200, Height = 840 };
        window.Loaded -= window.OnLoaded;
        window.Preferences = window.Preferences with
        {
            AutoCapture = new AutoCapturePreferences
            {
                Enabled = true, Folder = folder, Rules = [],
                NotResponding = CaptureRuleSetting.NotResponding with { Enabled = true }
            }.Normalized()
        };
        try
        {
            var anchor = DateTimeOffset.Now.AddSeconds(-90);
            for (var i = 0; i < 90; i++)
            {
                var frozen = i >= 60;
                ProcessUsage[] processes =
                [
                    new(4120, 3, "renderer", frozen ? 0.4 : 6, 280_000_000, 40_000)
                    {
                        AppName = "Example Renderer", ImagePath = @"C:\Tools\renderer.exe", HasAppWindow = true,
                        HasHadAppWindow = true, NotResponding = frozen
                    },
                    new(5210, 4, "indexer", 12 + i % 4, 90_000_000, 60_000_000)
                        { ImagePath = @"C:\Tools\indexer.exe", HasAppWindow = false }
                ];
                var full = new MonitorSample(anchor.AddSeconds(i), 20 + i % 5, processes, 0,
                    MonotonicTimestamp: Stopwatch.Frequency * (i + 1))
                {
                    IntervalSeconds = 1, IntervalCpuTicks = Environment.ProcessorCount * TimeSpan.TicksPerSecond,
                    Resources = new ResourceSample
                    {
                        UsedMemoryBytes = 21_000_000_000, TotalMemoryBytes = 32UL * 1_073_741_824, DiskName = "C:",
                        DiskActivePercent = 40 + i % 9
                    }
                };
                window.Session.Record(full, full);
                window.ObserveForCaptures(full);
            }

            if (window.CaptureMarkers is not [{ Fired.Process.Name: "renderer" } marker])
                throw new InvalidOperationException("One freeze must make one capture that names the app.");
            for (var wait = 0; wait < 100 && marker.ReportPath is null && !marker.WriteFailed; wait++)
                await Task.Delay(50, cancellationToken);
            if (marker.ReportPath is not { } path ||
                !(await File.ReadAllTextAsync(path, cancellationToken)).Contains(marker.Rule, StringComparison.Ordinal))
                throw new InvalidOperationException("The frozen app's report must be saved and name its rule.");
            window.Show();
            var gallery = new WindowDiagnostics(window);
            foreach (var theme in new[] { "Dark", "Light" })
            {
                window.Preferences = window.Preferences with { Theme = theme };
                window.ApplyTheme();
                window.RefreshVisiblePresentation();
                await gallery.CaptureGalleryVisualAsync((FrameworkElement)window.Content,
                    Path.Combine(output, $"frozen-app-{theme.ToLowerInvariant()}.png"), 1, cancellationToken);
            }
        }
        finally
        {
            window.CloseForFixture();
        }
    }

    private static void VerifyProcessCaptureRuleShortcut(MainWindow fixture)
    {
        const string executable = @"C:\Tools\node.exe";
        fixture.ProcessesTab.IsChecked = true;
        fixture.RefreshVisiblePresentation();
        var row = fixture.Processes.Rows.First(row => row.Represents((process, _) => process.ImagePath == executable));
        row.PrepareProcessMenu();
        var action = row.ContextMenu!.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, Strings.CaptureAddRuleMenu));
        var rules = fixture.Preferences.AutoCapture.Rules;
        var prefilled = false;
        _ = fixture.Dispatcher.BeginInvoke(() =>
        {
            var dialog = fixture.OwnedWindows.OfType<SettingsWindow>().Single();
            var captures = dialog.AutoCapture;
            prefilled = dialog.Section == SettingsSection.AutomaticCaptures &&
                        captures.CaptureTabs.SelectedItem == captures.TargetsTab &&
                        captures.RuleEditor.Visibility == Visibility.Visible &&
                        captures.TargetType.SelectedIndex == 0 && captures.TargetName.Text == executable;
            dialog.Close();
        });
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (!prefilled || !ReferenceEquals(rules, fixture.Preferences.AutoCapture.Rules))
            throw new InvalidOperationException(
                "The process capture shortcut must open a prefilled, uncommitted rule.");
    }

    private async Task CaptureAutoCaptureSettingsThemeAsync(MainWindow fixture, string reports, string output,
        string theme,
        Dictionary<string, double> overflow, CancellationToken cancellationToken)
    {
        fixture.Preferences = fixture.Preferences with { Theme = theme };
        fixture.ApplyTheme();
        var networkChange = new TaskCompletionSource<NetworkMonitoringChangeResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task? networkSave = null;
        var scoped = fixture.Preferences.AutoCapture with
        {
            Rules =
            [
                .. fixture.Preferences.AutoCapture.Rules,
                new(CaptureMetric.ApplicationCpu, true, 70, 10) { Target = "renderer.exe" },
                new(CaptureMetric.ServiceMemory, false, 512, 30) { Target = "Spooler" }
            ]
        };
        scoped = ExampleAlerts(scoped);
        var settings = new SettingsWindow(fixture.Preferences with { AutoCapture = scoped.Normalized() },
            captureFolder: reports,
            checkForUpdates: () => Task.FromResult(Strings.UpToDate),
            changeNetworkMonitoring: (_, _) => networkChange.Task)
        {
            Owner = fixture,
            GetGpuSample = () => new ResourceSample { GpuName = "Example GPU" }
        };
        try
        {
            settings.Show();
            foreach (var section in Enum.GetValues<SettingsSection>())
            {
                settings.ShowSection(section);
                if (settings.Section != section) continue;
                settings.UpdateLayout();
                overflow[$"{theme} {section}"] = Math.Round(settings.PageOverflow, 1);
                // These sections must show every setting without scrolling at full height.
                if (section is SettingsSection.Appearance or SettingsSection.Monitoring
                        or SettingsSection.Devices && settings.PageOverflow > 0.5 &&
                    !settings.HeightLimitedByWorkArea)
                    throw new InvalidOperationException(
                        $"Settings {section} scrolls by {settings.PageOverflow:F0} DIPs in {theme}.");
                var name = theme == "Dark"
                    ? $"settings-{section.ToString().ToLowerInvariant()}.png"
                    : $"settings-light-{section.ToString().ToLowerInvariant()}.png";
                await CaptureGalleryWindowAsync(settings, Path.Combine(output, name), cancellationToken);
                if (section == SettingsSection.AutomaticCaptures)
                    await CaptureScopedRuleEditorAsync(settings, output, theme, cancellationToken);

                if (section == SettingsSection.ProcessTraffic)
                {
                    settings.RemoveNetworkMonitoringServiceButton.BringIntoView();
                    settings.UpdateLayout();
                    var networkMonitoringName = theme == "Dark"
                        ? "settings-network-monitoring.png"
                        : "settings-light-network-monitoring.png";
                    await CaptureGalleryWindowAsync(settings, Path.Combine(output, networkMonitoringName),
                        cancellationToken);
                    if (NetworkSetupBroker.Supported)
                    {
                        await CaptureAutoCaptureNetworkUpdateAsync(settings, theme, output, cancellationToken);
                        settings.RefreshNetworkMonitoringState(NetworkMonitoringState.Disabled);
                        settings.ProcessNetworkMonitoringCheckBox.IsChecked = true;
                        networkSave = settings.SaveAsync();
                        await CaptureAutoCaptureNetworkBusyAsync(settings, networkChange, networkSave, theme, output,
                            cancellationToken);
                    }

                    settings.ScrollSettingsPageToTop();
                }
            }
        }
        finally
        {
            networkChange.TrySetResult(
                new NetworkMonitoringChangeResult(false, NetworkMonitoringState.Cancelled));
            if (networkSave is not null) await networkSave;
            settings.Close();
        }
    }

    private async Task CaptureScopedRuleEditorAsync(SettingsWindow settings, string output, string theme,
        CancellationToken cancellationToken)
    {
        var captures = settings.AutoCapture;
        captures.CaptureTabs.SelectedItem = captures.TargetsTab;
        settings.UpdateLayout();
        await CaptureGalleryWindowAsync(settings,
            Path.Combine(output, "settings-scoped-rules-" + theme + ".png"), cancellationToken);
        captures.AddRuleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        captures.TargetName.Text = @"C:\Tools\worker.exe";
        settings.UpdateLayout();
        if (!Equals(captures.TargetName.Foreground, captures.TargetName.FindResource("Text")))
            throw new InvalidOperationException(
                "The capture target field must use the settings text color.");
        await CaptureGalleryWindowAsync(settings,
            Path.Combine(output, "settings-scoped-editor-" + theme + ".png"), cancellationToken);
        captures.TargetType.SelectedIndex = 2;
        captures.TargetMetric.SelectedIndex = 1;
        captures.TargetName.Text = "router.example";
        settings.UpdateLayout();
        if (captures.ThresholdFields.Visibility != Visibility.Collapsed ||
            captures.DurationLabel.Text != Strings.CaptureProbeCount)
            throw new InvalidOperationException("The probe timeout editor must use a consecutive probe count.");
        await CaptureGalleryWindowAsync(settings,
            Path.Combine(output, "settings-probe-timeout-editor-" + theme + ".png"), cancellationToken);
        captures.DiscardRuleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        captures.CaptureTabs.SelectedItem = captures.BuiltInTab;
        settings.UpdateLayout();
        settings.ScrollSettingsPageToBottom();
        settings.UpdateLayout();
        await CaptureGalleryWindowAsync(settings,
            Path.Combine(output, "settings-capture-built-in-end-" + theme + ".png"), cancellationToken);
        captures.CaptureTabs.SelectedItem = captures.AlertsTab;
        settings.ScrollSettingsPageToTop();
        settings.UpdateLayout();
        await CaptureGalleryWindowAsync(settings,
            Path.Combine(output, "settings-alerts-" + theme + ".png"), cancellationToken);
        captures.CaptureTabs.SelectedItem = captures.ReportTab;
        settings.ScrollSettingsPageToTop();
        settings.UpdateLayout();
        await CaptureGalleryWindowAsync(settings,
            Path.Combine(output, "settings-capture-report-options-" + theme + ".png"), cancellationToken);
    }

    private async Task CaptureAutoCaptureNetworkUpdateAsync(SettingsWindow settings, string theme, string output,
        CancellationToken cancellationToken)
    {
        settings.RefreshNetworkMonitoringState(NetworkMonitoringState.UpdateRequired);
        if (settings.ProcessNetworkMonitoringStatus.Text !=
            Strings.NetworkProcessMonitoringUpdateRequired)
            throw new InvalidOperationException(
                "Incompatible service needs the localized update-required state.");
        await CaptureGalleryWindowAsync(settings, Path.Combine(output,
                theme == "Dark"
                    ? "settings-network-update-required.png"
                    : "settings-light-network-update-required.png"),
            cancellationToken);
    }

    private async Task CaptureAutoCaptureNetworkBusyAsync(SettingsWindow settings,
        TaskCompletionSource<NetworkMonitoringChangeResult> networkChange,
        Task networkSave, string theme, string output, CancellationToken cancellationToken)
    {
        await Dispatcher.Yield(
            DispatcherPriority.Background);
        if (settings.Navigation.IsEnabled || settings.SaveButton.IsEnabled)
            throw new InvalidOperationException(
                "Setup must disable navigation and repeated saves.");
        await CaptureGalleryWindowAsync(settings, Path.Combine(output,
                theme == "Dark"
                    ? "settings-network-busy.png"
                    : "settings-light-network-busy.png"),
            cancellationToken);
        networkChange.TrySetResult(
            new NetworkMonitoringChangeResult(false, NetworkMonitoringState.Cancelled));
        await networkSave;
    }

    private static void VerifyAutoCaptureScenarioToolbar(MainWindow fixture)
    {
        Rect Bounds(FrameworkElement element)
        {
            return element.TransformToAncestor(fixture.ResourceHeader)
                .TransformBounds(new Rect(new Point(), element.RenderSize));
        }

        var historyActions = Bounds(fixture.ChartHistoryActions);
        if (historyActions.Right > fixture.ResourceHeader.ActualWidth ||
            Bounds(fixture.ChartTypeSelector).Right > historyActions.Left)
            throw new InvalidOperationException("Chart toolbar actions overlap or leave the toolbar at minimum width.");

        if (Bounds(fixture.FlightRecorderButton).Right > Bounds(fixture.CapturesButton).Left ||
            Bounds(fixture.CapturesButton).Right > Bounds(fixture.ChartPanelToggle).Left ||
            !ReferenceEquals(ButtonIcon.GetData(fixture.FlightRecorderButton), ButtonIcon.History))
            throw new InvalidOperationException(
                "History and Auto Captures must sit in order before the collapse button.");

        var range = fixture.RangeSelector.TransformToAncestor(fixture.ChartFooter)
            .TransformBounds(new Rect(fixture.RangeSelector.RenderSize));
        var pause = fixture.ChartViewButton.TransformToAncestor(fixture.ChartFooter)
            .TransformBounds(new Rect(fixture.ChartViewButton.RenderSize));
        if (pause.Left < 0 || pause.Right >= range.Left || range.Right > fixture.ChartFooter.ActualWidth ||
            Math.Abs(pause.Top + pause.Height / 2 - range.Top - range.Height / 2) > 1)
            throw new InvalidOperationException(
                "The pause action and range chips must fit on the same chart footer row.");
    }
}
