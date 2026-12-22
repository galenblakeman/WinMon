using System.Globalization;
// Exact stored layout values and channels returned by Max require exact comparison.
// ReSharper disable CompareOfFloatsByEqualityOperator

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MonCore.Windows.Monitoring;
using WinMon.Preferences;
using WinMon.Controls;
using WinMon.Monitoring;
using MonCore.Monitoring;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    private async Task CaptureActivityPanelAsync(string output, CancellationToken cancellationToken)
    {
        var original = window.Preferences;
        var originalWidth = window.Width;
        var originalHeight = window.Height;
        var originalTab = window.ServicesTab.IsChecked == true ? window.ServicesTab :
            window.UsageTab.IsChecked == true ? window.UsageTab :
            window.ConnectionsTab.IsChecked == true ? window.ConnectionsTab :
            window.StartupAppsTab.IsChecked == true ? window.StartupAppsTab : window.ProcessesTab;
        try
        {
            await VerifySavedActivityTabsAsync();
            await CaptureStartupAppsAsync();
            await CaptureProcessTreeAsync();
            await CapturePanelHeadersAsync();
            var split = await CaptureResizedActivityAsync();
            await CaptureCollapsedChartAsync(split.ChartHeight, split.PanelHeight, split.SavedRatio);
            await VerifyChartPreferenceRoundTripAsync(split.SavedRatio);
            await CaptureChartSelectorsAsync(split.ChartHeight, split.SavedRatio);
            await CaptureRestoredActivityAsync(split.PanelHeight, split.SavedRatio, split.Search);
            await VerifyActivityPreferenceRoundTripAsync(split.SavedRatio);

            await File.WriteAllTextAsync(Path.Combine(output, "activity-panel-passed.txt"),
                "Collapse, restore, resized split, all tabs, focus, Compact view and persisted restart checks passed.",
                cancellationToken);
        }
        finally
        {
            window.Preferences = original;
            window.ApplyActivityPanel();
            originalTab.IsChecked = true;
            window.Width = originalWidth;
            window.Height = originalHeight;
            window.ApplyTheme();
            window.RefreshPresentation();
        }

        async Task VerifySavedActivityTabsAsync()
        {
            var tabs = new[] { window.ProcessesTab, window.ServicesTab, window.UsageTab, window.ConnectionsTab,
                window.StartupAppsTab };
            var tabStore = new PreferenceStore(Path.Combine(output, "activity-tab-settings.json"));
            for (var selected = 0; selected < tabs.Length; selected++)
            {
                tabs[selected].IsChecked = true;
                if (window.Preferences.SelectedActivityTab != selected)
                    throw new InvalidOperationException(
                        "Selecting an activity tab did not update its saved preference.");
                window.SetActivityPanelCollapsed(true);
                await tabStore.SaveAsync(window.Preferences, cancellationToken);
                var tabRestored = new MainWindow(true) { Preferences = await tabStore.LoadAsync(cancellationToken) };
                try
                {
                    tabRestored.RestoreActivityTab();
                    tabRestored.ApplyActivityPanel();
                    var restoredTabs = new[]
                    {
                        tabRestored.ProcessesTab, tabRestored.ServicesTab,
                        tabRestored.UsageTab, tabRestored.ConnectionsTab, tabRestored.StartupAppsTab
                    };
                    if (restoredTabs[selected].IsChecked != true || !tabRestored.Preferences.ActivityPanelCollapsed ||
                        tabRestored.ActivityBody.Visibility != Visibility.Collapsed)
                        throw new InvalidOperationException(
                            "The saved activity tab did not restore with its collapsed panel.");
                    restoredTabs[(selected + 1) % tabs.Length].IsChecked = true;
                    if (tabRestored.Preferences.ActivityPanelCollapsed ||
                        tabRestored.Preferences.SelectedActivityTab != (selected + 1) % tabs.Length)
                        throw new InvalidOperationException(
                            "Changing a restored activity tab did not expand and remember it.");
                }
                finally
                {
                    tabRestored.CloseForFixture();
                }
            }
        }

        async Task CaptureStartupAppsAsync()
        {
            window.StartupAppsTab.IsChecked = true;
            window.SetActivityPanelCollapsed(false);
            window.SetChartPanelCollapsed(true);
            window.Width = 1000;
            window.Height = 800;
            var startupEntries = new[]
            {
                new StartupEntry("Example sync application", WindowsStartupSource.UserRun,
                    @"C:\Program Files\Example\sync.exe", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
                    State: WindowsStartupState.Enabled),
                new StartupEntry("Example cleanup", WindowsStartupSource.MachineRunOnce, @"C:\Example\cleanup.exe",
                    @"HKLM\Software\Microsoft\Windows\CurrentVersion\RunOnce", State: WindowsStartupState.Enabled),
                new StartupEntry("Example updater", WindowsStartupSource.ScheduledTask, @"C:\Example\update.exe",
                    @"\Example updater", State: WindowsStartupState.Disabled),
                new StartupEntry("Example chat", WindowsStartupSource.PackagedApp, @"C:\Example\chat.exe",
                    @"Example.Chat_1.0.0.0_x64__example\Start", State: WindowsStartupState.Unknown),
                new StartupEntry("Example Windows task", WindowsStartupSource.WindowsTask, "",
                    @"\Microsoft\Windows\Example\Task", State: WindowsStartupState.Enabled)
            };
            window.StartupAppsView.Update(startupEntries, true);
            window.StartupAppsView.UpdateLoad(new StartupLoad(
                new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 12, 4, 12, 2, 0, TimeSpan.Zero),
                [new AppUsage("example", "sync", @"C:\Program Files\Example\sync.exe", "Example sync application", "",
                    12_000_000, 3_400_000, null, 1, 0, true, null)]));
            window.UpdateLayout();
            await CaptureAsync(Path.Combine(output, "startup-apps-dark.png"), 1, cancellationToken);
            window.Preferences = window.Preferences with { Theme = "Light" };
            window.ApplyTheme();
            window.StartupAppsView.Update(startupEntries, false,
                [WindowsStartupSource.ScheduledTask, WindowsStartupSource.PackagedApp]);
            window.Width = window.MinWidth;
            window.UpdateLayout();
            await CaptureAsync(Path.Combine(output, "startup-apps-light-minimum.png"), 1, cancellationToken);
            if (window.StartupAppsView.Rows.Items.Count != 4)
                throw new InvalidOperationException("Startup Apps must leave out Windows tasks until they are requested.");
            var culture = Strings.Culture;
            try
            {
                Strings.SetCulture(CultureInfo.GetCultureInfo("de"));
                window.StartupAppsView.WindowsTasks.IsChecked = true;
                window.UpdateLayout();
                if (window.StartupAppsView.Rows.Items.Count != 5)
                    throw new InvalidOperationException("Startup Apps must list Windows tasks on request.");
                await CaptureAsync(Path.Combine(output, "startup-apps-light-minimum-de.png"), 1, cancellationToken);
            }
            finally
            {
                window.StartupAppsView.WindowsTasks.IsChecked = false;
                Strings.SetCulture(culture);
            }
            window.Preferences = window.Preferences with { Theme = original.Theme };
            window.ApplyTheme();
            window.StartupAppsView.Update(startupEntries, true);
            window.SetChartPanelCollapsed(false);
        }

        async Task CaptureProcessTreeAsync()
        {
            var processes = new[]
            {
                TreeProcess(4100, 0, "explorer", "File Explorer", 0.4),
                TreeProcess(4200, 4100, "studio", "Example Studio", 3.1),
                TreeProcess(4300, 4200, "language-server", "", 1.2),
                TreeProcess(4400, 4200, "build", "", 12.5),
                TreeProcess(4500, 4400, "compiler", "", 24.8),
                TreeProcess(4600, 4100, "browser", "Example Browser", 1.6),
                TreeProcess(4700, 4600, "browser", "Example Browser", 0.7),
                TreeProcess(4800, 9999, "updater", "Example updater", 0.1)
            };
            var sample = new MonitorSample(DateTimeOffset.Now, 46, processes, 0)
                { IntervalSeconds = 1, IntervalCpuTicks = TimeSpan.TicksPerSecond };
            window.ProcessesTab.IsChecked = true;
            window.SetChartPanelCollapsed(true);
            window.Preferences = window.Preferences with { GroupProcesses = false, ProcessTree = true };
            window.UpdateActivityTopAvailability();
            window.Processes.RefreshRequested += ShowTree;
            var culture = Strings.Culture;
            try
            {
                window.Width = 1000;
                window.Height = 800;
                ShowTree();
                if (window.ActivityTopSelector.IsEnabled || window.Processes.TreeChip.IsChecked != true ||
                    VisibleRows().Length != processes.Length)
                    throw new InvalidOperationException("The process tree must list every process.");
                await CaptureAsync(Path.Combine(output, "process-tree-dark.png"), 1, cancellationToken);
                window.Preferences = window.Preferences with { Theme = "Light" };
                window.ApplyTheme();
                ShowTree();
                await CaptureAsync(Path.Combine(output, "process-tree-light.png"), 1, cancellationToken);
                window.Width = window.MinWidth;
                window.UpdateLayout();
                Strings.SetCulture(CultureInfo.GetCultureInfo("de"));
                ShowTree();
                var browser = VisibleRows().First(row => row.Identity == ProcessRow.IdentityOf(processes[5], false));
                Click(browser.BranchButton!);
                if (VisibleRows().Length != processes.Length - 1)
                    throw new InvalidOperationException("Collapsing a branch must hide its processes.");
                await CaptureAsync(Path.Combine(output, "process-tree-light-minimum-de.png"), 1, cancellationToken);
                await CaptureTreeDialogAsync("light-de");
                Click(browser.BranchButton!);
                Strings.SetCulture(culture);
                window.Preferences = window.Preferences with { Theme = original.Theme };
                window.ApplyTheme();
                await CaptureTreeDialogAsync("dark");
            }
            finally
            {
                Strings.SetCulture(culture);
                window.Processes.RefreshRequested -= ShowTree;
                window.Preferences = window.Preferences with
                {
                    Theme = original.Theme, GroupProcesses = original.GroupProcesses,
                    ProcessTree = original.ProcessTree
                };
                window.ApplyTheme();
                window.UpdateActivityTopAvailability();
                window.SetChartPanelCollapsed(false);
                window.RefreshPresentation();
            }

            ProcessRow[] VisibleRows() =>
                window.Processes.Rows.Where(row => row.Visibility == Visibility.Visible).ToArray();

            // Shows fixed processes without adding them to the window's history.
            void ShowTree()
            {
                window.Processes.Update(new ProcessListFrame([sample], sample, sample, null, sample, sample, false, null,
                    window.ActualWidth >= 720, ProcessListSettings.From(window.Preferences)));
                window.UpdateLayout();
            }

            async Task CaptureTreeDialogAsync(string name)
            {
                var tree = ProcessTree.Subtree(processes[1], processes);
                // Shown without waiting for an answer; diagnostics never end a process.
                var dialog = new ProcessActionDialog(ProcessesView.TreeConfirmation(processes[1], tree), true,
                    Strings.EndProcessTree) { Owner = window };
                try
                {
                    dialog.Show();
                    dialog.UpdateLayout();
                    await CaptureGalleryVisualAsync((FrameworkElement)dialog.Content,
                        Path.Combine(output, $"process-tree-dialog-{name}.png"), 1, cancellationToken);
                }
                finally
                {
                    dialog.Close();
                }
            }

            static ProcessUsage TreeProcess(int id, int parent, string name, string application, double cpu) =>
                new(id, id, name, cpu, (ulong)id * 40_000, 90_000 * cpu)
                {
                    ParentProcessId = parent, AppName = application, HasAppWindow = application.Length > 0,
                    PrivateBytes = (ulong)id * 30_000, ThreadCount = id / 200, HandleCount = id / 10
                };
        }

        async Task CapturePanelHeadersAsync()
        {
            window.Width = 1000;
            window.Height = 1000;
            window.ProcessesTab.IsChecked = true;
            window.SetActivityPanelCollapsed(false);
            window.UpdateLayout();
            foreach (var height in new[] { 900, 720, 600 })
            {
                window.Height = height;
                foreach (var tab in new[] { window.ProcessesTab, window.ServicesTab, window.UsageTab })
                {
                    tab.IsChecked = true;
                    window.UpdateLayout();
                    ValidateActivityHeaderLayout(window.ResourceHeader);
                    ValidateActivityHeaderLayout(window.ActivityHeader);
                    var chartRight = window.ChartPanelToggle
                        .TranslatePoint(new Point(window.ChartPanelToggle.ActualWidth, 0), window.FullView).X;
                    var activityRight = window.ActivityPanelToggle
                        .TranslatePoint(new Point(window.ActivityPanelToggle.ActualWidth, 0), window.FullView).X;
                    if (Math.Abs(chartRight - activityRight) > 0.5)
                        throw new InvalidOperationException(
                            "Chart and activity chevrons have different right margins.");
                    ValidateActivityHeaderLayout(tab == window.ProcessesTab ? window.Processes.ProcessHeader :
                        tab == window.ServicesTab ? window.ServiceView.ToolbarHeader : window.UsageView.ToolbarHeader);
                    await CaptureAsync(Path.Combine(output, $"headers-{tab.Name}-{height}.png"), 1, cancellationToken);
                }
            }
        }

        async Task<(double PanelHeight, double ChartHeight, double SavedRatio, string Search)> CaptureResizedActivityAsync()
        {
            window.ProcessesTab.IsChecked = true;
            window.Height = 1000;
            window.UpdateLayout();
            window.ChartProcessDivider.RaiseEvent(new DragStartedEventArgs(0, 0)
                { RoutedEvent = Thumb.DragStartedEvent });
            window.ChartProcessDivider.RaiseEvent(new DragDeltaEventArgs(0, -35)
                { RoutedEvent = Thumb.DragDeltaEvent });
            window.ChartProcessDivider.RaiseEvent(new DragCompletedEventArgs(0, -35, false)
                { RoutedEvent = Thumb.DragCompletedEvent });
            window.UpdateLayout();
            var panelHeight = window.ProcessesAreaRow.ActualHeight;
            var chartHeight = window.ChartAreaRow.ActualHeight;
            var resizedRatio = window.ProcessesAreaRow.Height.Value / window.ChartAreaRow.Height.Value;
            window.SetCompactView(true);
            if (Math.Abs(window.Preferences.ActivityPanelRatio - resizedRatio) > 0.001)
                throw new InvalidOperationException(
                    "Entering Compact view did not retain the resized split for a later restart.");
            window.SetCompactView(false);
            window.UpdateLayout();
            var search = window.ActivitySearchBox.Text;
            await CaptureAsync(Path.Combine(output, "activity-panel-expanded.png"), 1, cancellationToken);
            window.ActivitySearchBox.Focus();
            Click(window.ActivityPanelToggle);
            window.UpdateLayout();
            if (!window.Preferences.ActivityPanelCollapsed || window.ActivityBody.IsVisible ||
                window.ChartProcessDivider.IsVisible || window.ProcessesAreaRow.ActualHeight > 45 ||
                window.ChartAreaRow.ActualHeight < chartHeight + panelHeight - 45 ||
                !window.ActivityPanelToggle.IsKeyboardFocused ||
                AutomationProperties.GetName(window.ActivityPanelToggle) != Strings.ExpandActivityPanel)
                throw new InvalidOperationException(
                    "Activity collapse did not reclaim space, preserve the header, or restore focus.");
            var savedRatio = window.Preferences.ActivityPanelRatio;
            window.SetActivityPanelCollapsed(false);
            window.UpdateLayout();
            return (panelHeight, chartHeight, savedRatio, search);
        }

        async Task CaptureCollapsedChartAsync(double chartHeight, double panelHeight, double savedRatio)
        {
            window.OverallGraph.Focus();
            Click(window.ChartPanelToggle);
            window.UpdateLayout();
            if (!window.Preferences.ChartPanelCollapsed || window.ChartBody.IsVisible ||
                window.ChartProcessDivider.IsVisible || window.ChartAreaRow.ActualHeight > 0.5 ||
                !window.ChartPanelToggle.IsKeyboardFocused ||
                window.ProcessesAreaRow.ActualHeight < chartHeight + panelHeight - 1 ||
                AutomationProperties.GetName(window.ChartPanelToggle) != Strings.ExpandChartPanel)
                throw new InvalidOperationException("Chart collapse did not reclaim space or restore focus.");
            await CaptureAsync(Path.Combine(output, "chart-panel-collapsed-dark.png"), 1, cancellationToken);
            window.SetActivityPanelCollapsed(true);
            window.UpdateLayout();
            if (window.ChartBody.IsVisible || window.ActivityBody.IsVisible || !window.ChartPanelToggle.IsVisible ||
                !window.ActivityPanelToggle.IsVisible)
                throw new InvalidOperationException("Both collapsed panels must retain their restore buttons.");
            await CaptureAsync(Path.Combine(output, "chart-panel-both-collapsed.png"), 1, cancellationToken);
            window.SetCompactView(true);
            window.SetCompactView(false);
            window.SetActivityPanelCollapsed(false);
            if (!window.Preferences.ChartPanelCollapsed || window.Preferences.ActivityPanelRatio != savedRatio)
                throw new InvalidOperationException("Collapsing both panels or Compact view changed the saved split.");
            window.Preferences = window.Preferences with { Theme = "Light" };
            window.ApplyTheme();
            window.Width = window.MinWidth;
            window.Height = 600;
            window.UpdateLayout();
            await CaptureAsync(Path.Combine(output, "chart-panel-collapsed-light-minimum.png"), 1.5, cancellationToken);
        }

        async Task VerifyChartPreferenceRoundTripAsync(double savedRatio)
        {
            var chartStore = new PreferenceStore(Path.Combine(output, "chart-panel-settings.json"));
            await chartStore.SaveAsync(window.Preferences, cancellationToken);
            var chartRestored = new MainWindow(true) { Preferences = await chartStore.LoadAsync(cancellationToken) };
            try
            {
                chartRestored.ApplyActivityPanel();
                if (chartRestored.ChartBody.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("Saved chart collapse did not restore in a new window.");
                chartRestored.SetChartPanelCollapsed(false);
                if (Math.Abs(chartRestored.ProcessesAreaRow.Height.Value / chartRestored.ChartAreaRow.Height.Value -
                             savedRatio) > 0.001)
                    throw new InvalidOperationException("Chart expansion did not restore the saved split.");
            }
            finally
            {
                chartRestored.CloseForFixture();
            }
        }

        async Task CaptureChartSelectorsAsync(double chartHeight, double savedRatio)
        {
            Click(window.ChartPanelToggle);
            window.Width = 1000;
            window.Height = 1000;
            window.UpdateLayout();
            if (!window.ChartBody.IsVisible || Math.Abs(window.ChartAreaRow.ActualHeight - chartHeight) > 1)
                throw new InvalidOperationException("Chart expansion did not restore its previous size.");
            window.SetChartPanelCollapsed(true);
            window.BuildRangeChips();
            window.BuildChartSelectors();
            if (!window.Preferences.ChartPanelCollapsed)
                throw new InvalidOperationException("Rebuilding chart selectors expanded the chart.");
            foreach (var change in new Action[]
                     {
                         () => window.ChartTypeSelector.SelectedIndex =
                             window.ChartTypeSelector.SelectedIndex == 0 ? 1 : 0,
                         () => window.RangeSelector.Children.OfType<RadioButton>().First(chip => chip.IsChecked != true)
                             .IsChecked = true,
                         () => Click(window.ChartViewButton),
                         () => Click(window.ChartViewButton)
                     })
            {
                window.SetChartPanelCollapsed(true);
                change();
                window.UpdateLayout();
                if (window.Preferences.ChartPanelCollapsed || !window.ChartBody.IsVisible ||
                    window.Preferences.ActivityPanelRatio != savedRatio)
                    throw new InvalidOperationException(
                        "Changing a chart selector did not expand the chart with its saved split.");
            }

            await CaptureAsync(Path.Combine(output, "chart-panel-selector-expanded.png"), 1, cancellationToken);
        }

        async Task CaptureRestoredActivityAsync(double panelHeight, double savedRatio, string search)
        {
            window.SetActivityPanelCollapsed(true);
            window.Preferences = window.Preferences with { Theme = original.Theme };
            window.ApplyTheme();
            await CaptureAsync(Path.Combine(output, "activity-panel-collapsed-dark.png"), 1, cancellationToken);
            window.Preferences = window.Preferences with { Theme = "Light" };
            window.ApplyTheme();
            window.Width = window.MinWidth;
            window.UpdateLayout();
            await CaptureAsync(Path.Combine(output, "activity-panel-collapsed-light-minimum.png"), 1.5,
                cancellationToken);
            window.Height = 800;
            window.SetCompactView(true);
            window.SetCompactView(false);
            if (!window.Preferences.ActivityPanelCollapsed || window.ActivityBody.Visibility != Visibility.Collapsed ||
                window.Preferences.ActivityPanelRatio != savedRatio)
                throw new InvalidOperationException("Compact view changed the saved activity-panel state or split.");
            Click(window.ActivityPanelToggle);
            window.UpdateLayout();
            if (window.ProcessesAreaRow.ActualHeight < 200 || window.ChartAreaRow.ActualHeight < 160)
                throw new InvalidOperationException("Expanding after a resize violated the chart or activity minimum.");
            window.Width = 1000;
            window.Height = 1000;
            window.UpdateLayout();
            if (Math.Abs(window.ProcessesAreaRow.ActualHeight - panelHeight) > 1 ||
                window.ActivitySearchBox.Text != search)
                throw new InvalidOperationException("Activity expansion did not restore its previous size and search.");
            foreach (var tab in new[] { window.ProcessesTab, window.ServicesTab, window.UsageTab })
            {
                window.SetActivityPanelCollapsed(true);
                tab.IsChecked = true;
                Click(tab);
                if (window.Preferences.ActivityPanelCollapsed || window.ActivityBody.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Clicking an activity tab did not expand the panel.");
            }
        }

        async Task VerifyActivityPreferenceRoundTripAsync(double savedRatio)
        {
            // Recreate the layout from persisted settings, as startup does, without touching the user's store.
            window.SetActivityPanelCollapsed(true);
            var store = new PreferenceStore(Path.Combine(output, "activity-panel-settings.json"));
            await store.SaveAsync(window.Preferences, cancellationToken);
            var restored = new MainWindow(true) { Preferences = await store.LoadAsync(cancellationToken) };
            try
            {
                restored.ApplyActivityPanel();
                if (restored.ActivityBody.Visibility != Visibility.Collapsed ||
                    restored.Preferences.ActivityPanelRatio != savedRatio)
                    throw new InvalidOperationException("Saved activity-panel state did not restore in a new window.");
                restored.SetActivityPanelCollapsed(false);
                if (Math.Abs(restored.ProcessesAreaRow.Height.Value / restored.ChartAreaRow.Height.Value - savedRatio) >
                    0.001)
                    throw new InvalidOperationException("A restarted window did not restore the saved split.");
            }
            finally
            {
                restored.CloseForFixture();
            }
        }

        static void Click(ButtonBase button)
        {
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
    }

    internal void ValidateActivityHeaderLayout(FrameworkElement header)
    {
        var bounds = header.TransformToAncestor(window.FullView).TransformBounds(new Rect(header.RenderSize));
        if (Math.Abs(bounds.Left) > 0.5 || Math.Abs(bounds.Right - window.FullView.ActualWidth) > 0.5)
            throw new InvalidOperationException(
                $"Header {header.Name} does not span the full view at height {window.Height}: {bounds}.");
        // Layout clipping can occur without ClipToBounds when row minimums exceed the available height.
        for (var parent = VisualTreeHelper.GetParent(header);
             parent is FrameworkElement element;
             parent = VisualTreeHelper.GetParent(parent))
        {
            var clip = LayoutInformation.GetLayoutClip(element);
            if (clip is null) continue;
            var local = header.TransformToAncestor(element).TransformBounds(new Rect(header.RenderSize));
            if (local.Left < clip.Bounds.Left - 0.5 || local.Right > clip.Bounds.Right + 0.5)
                throw new InvalidOperationException(
                    $"Header {header.Name} is clipped horizontally at height {window.Height} by {element.GetType().Name}.");
        }
    }
}
