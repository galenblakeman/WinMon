using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    // Keep the Usage workflow separate from ranking, captured navigation and archive scopes.
    private static async Task<Dictionary<string, object>> CaptureUsageRankingAsync(MainWindow fixture,
        string output, CancellationToken cancellationToken)
    {
        fixture.Show();
        fixture.ActivityTopSelector.SelectedValue = 20;
        NavigateFromProcessesToUsage(fixture);
        await CaptureServiceWindowAsync(fixture, Path.Combine(output, "usage-from-processes.png"), cancellationToken);
        fixture.UsageTab.IsChecked = true;
        VerifyUsageCounts(fixture);
        var view = fixture.UsageView;
        view.Rows.SelectedItem = view.Rows.Items.Cast<UsageDisplayRow>().First();
        var checks = new Dictionary<string, object>();
        foreach (var theme in new[] { "Dark", "Light" })
        {
            fixture.Preferences = fixture.Preferences with { Theme = theme };
            fixture.ApplyTheme();
            fixture.RefreshVisiblePresentation();
            await CaptureServiceWindowAsync(fixture,
                Path.Combine(output, $"usage-{theme.ToLowerInvariant()}.png"), cancellationToken);
        }

        RecordUsageRankingChecks(fixture, view, checks);
        return checks;
    }

    private static void NavigateFromProcessesToUsage(MainWindow fixture)
    {
        var processTarget = fixture.Session.LatestFull!.Processes.First(process => process.AppName == "Google Chrome");
        fixture.Processes.ShowGroup(processTarget);
        fixture.RefreshVisiblePresentation();
        var usageLink = fixture.Processes.ProcessActions.CreateMoreMenu()!.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, Strings.ShowInUsage));
        if (!usageLink.IsEnabled)
            throw new InvalidOperationException("Process navigation must work before Usage has ever been opened.");
        usageLink.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (fixture.UsageTab.IsChecked != true || fixture.UsageView.Rows.SelectedItem is not UsageDisplayRow
            {
                App.ImagePath: var targetPath
            } || targetPath != processTarget.ImagePath)
            throw new InvalidOperationException("Process navigation must reveal the same executable in Usage.");
    }

    private static void VerifyUsageCounts(MainWindow fixture)
    {
        var apps = fixture.Session.Usage.Apps;
        if (fixture.UsageView.UsageTotalValue.Text != MainWindow.CompactCount((uint)apps.Count) ||
            fixture.UsageView.UsageActiveValue.Text !=
            MainWindow.CompactCount((uint)apps.Count(app => app.Running > 0)) ||
            fixture.UsageView.UsageCounts.Visibility != Visibility.Visible ||
            fixture.Processes.SystemCounts.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Usage tab did not show total and active app counts.");
    }

    private static void RecordUsageRankingChecks(MainWindow fixture, UsageView view,
        Dictionary<string, object> checks)
    {
        var rows = view.Rows.Items.Cast<UsageDisplayRow>().ToArray();
        if (rows.Length != 6 || rows[0].App?.AppName != "Google Chrome")
            throw new InvalidOperationException("Usage must list every app, Google Chrome first by CPU time.");
        checks["Rows"] = rows.Select(r => new { r.Name, r.CpuTime, r.Share, r.Processes, r.LastActive }).ToArray();

        view.IoHeader.RaiseEvent(new MouseButtonEventArgs(
            Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonUpEvent
        });
        if (view.Rows.Items.Cast<UsageDisplayRow>().First().App?.AppName != "Example Setup")
            throw new InvalidOperationException("Ranking by I/O must put the installer first.");
        if (fixture.Preferences.UsageSortColumn != (int)UsageSort.Io)
            throw new InvalidOperationException("The Usage ranking must be stored in preferences.");
        checks["Report"] = UsageText.Report(new UsageFrame(fixture.Session.Usage.Apps,
            fixture.Session.Usage.MachineBusyTicks, fixture.Session.Usage.NotAttributedCpuTicks,
            fixture.Session.Usage.Since, fixture.Session.LatestFull?.Timestamp, false), view.Settings, "");

    }

    private static async Task CaptureUsageNavigationAsync(MainWindow fixture, string output,
        Dictionary<string, object> checks, CancellationToken cancellationToken)
    {
        var view = fixture.UsageView;
        NavigateFromExitedUsage(fixture);
        await CaptureServiceWindowAsync(fixture, Path.Combine(output, "usage-show-exited.png"), cancellationToken);

        var chrome = fixture.Session.Usage.Apps.Single(a => a.AppName == "Google Chrome");
        fixture.SelectedSample = null;
        fixture.ShowUsageInProcesses(chrome);
        if (fixture.SelectedSample is not null)
            throw new InvalidOperationException("Show in Processes must stay live for a running app.");

        fixture.SelectedSample = fixture.Session.History.Samples[59];
        fixture.UsageTab.IsChecked = true;
        fixture.RefreshVisiblePresentation();
        var period = RecordUsagePeriodChecks(fixture, checks);
        await CaptureServiceWindowAsync(fixture, Path.Combine(output, "usage-recorded-period.png"), cancellationToken);
        VerifyPeriodNavigationAndRestoreLive(fixture, view, period);
    }

    private static void NavigateFromExitedUsage(MainWindow fixture)
    {
        var setup = fixture.Session.Usage.Apps.Single(a => a.Name == "setup");
        fixture.ShowUsageInProcesses(setup);
        if (fixture.ProcessesTab.IsChecked != true || fixture.SelectedSample is not { } moment ||
            setup.LastActive?.Matches(moment) != true || fixture.Processes.GroupedChip.IsChecked != true)
            throw new InvalidOperationException(
                "Show in Processes must open Capture at the exited app's last active sample, grouped.");
    }

    private static void VerifyPeriodNavigationAndRestoreLive(MainWindow fixture, UsageView view, UsageFrame period)
    {
        var selected = fixture.SelectedSample;
        fixture.ShowUsageInProcesses(period.Apps.Single(app => app.AppName == "Google Chrome"));
        if (!ReferenceEquals(fixture.SelectedSample, selected))
            throw new InvalidOperationException("Navigating from period Usage must preserve the captured moment.");
        fixture.SelectedSample = null;
        fixture.UsageTab.IsChecked = true;
        fixture.RefreshVisiblePresentation();
        if (fixture.CurrentUsageFrame().Capturing || !view.ResetUsage.IsEnabled)
            throw new InvalidOperationException("Live Usage must restore session totals and Reset.");
        if (fixture.CaptureCoverage.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Live view must hide Capture coverage.");
    }

    private static UsageFrame RecordUsagePeriodChecks(MainWindow fixture, Dictionary<string, object> checks)
    {
        var view = fixture.UsageView;
        var period = fixture.CurrentUsageFrame();
        VerifyRecordedUsagePeriod(fixture, view, period);
        checks["PeriodReport"] = UsageText.Report(period, view.Settings, "");
        string? copiedCapture = null;
        fixture.CopySnapshot(text => copiedCapture = text);
        if (copiedCapture is null || !copiedCapture.Contains(view.CaptureReport(period), StringComparison.Ordinal))
            throw new InvalidOperationException("Copy capture must append the selected period Usage view.");
        checks["CopiedCapture"] = copiedCapture;
        if (!fixture.CaptureCoverage.Text.Contains(Strings.HistorySelectedAvailable, StringComparison.Ordinal) ||
            !fixture.HistoryCoverageDetails().Contains(Strings.Services, StringComparison.Ordinal))
            throw new InvalidOperationException("Capture coverage must describe the active period and other views.");
        return period;
    }

    private static void VerifyRecordedUsagePeriod(MainWindow fixture, UsageView view, UsageFrame period)
    {
        if (!period.Capturing || period.Apps.Single(app => app.Name == "setup").Running != 1 ||
            period.Latest != fixture.SelectedSample!.Timestamp || view.ResetUsage.IsEnabled ||
            period.Apps.Sum(app => app.CpuTicks) >= fixture.Session.Usage.Apps.Sum(app => app.CpuTicks))
            throw new InvalidOperationException("Capture Usage must show recorded period totals, not live totals.");
    }

    private static async Task CaptureUsageArchiveScopesAsync(MainWindow fixture, string output,
        CancellationToken cancellationToken)
    {
        var view = fixture.UsageView;
        var archive = new UsageArchive();
        foreach (var sample in fixture.Session.History.Samples) archive.Add(sample);
        archive.Add(fixture.Session.LatestFull! with
        {
            Timestamp = DateTimeOffset.Now.AddDays(-1), MonotonicTimestamp = 0
        });
        fixture.DailyUsageArchive = archive;
        fixture.SelectedSample = null;
        fixture.UsageTab.IsChecked = true;
        foreach (var theme in new[] { "Dark", "Light" })
        {
            fixture.Preferences = fixture.Preferences with { Theme = theme };
            fixture.ApplyTheme();
            view.ArchiveScope.SelectedIndex = 1;
            fixture.RefreshVisiblePresentation();
            var day = fixture.CurrentUsageFrame();
            if (day.Apps.Count == 0 || view.ResetUsage.IsEnabled || day.Notice is null)
                throw new InvalidOperationException(
                    "Daily Usage must show saved observations without enabling session reset.");
            await CaptureServiceWindowAsync(fixture, Path.Combine(output, "usage-day-" + theme + ".png"),
                cancellationToken);
            if (view.ArchivePicker is not { } picker)
                throw new InvalidOperationException("Daily Usage date picker was not loaded.");
            if (picker.Template.FindName("PART_Button", picker) is not Button)
                throw new InvalidOperationException("Daily Usage calendar button was not created.");
            picker.IsDropDownOpen = true;
            try
            {
                if (picker.Template.FindName("PART_Popup", picker) is not Popup
                    {
                        Child: FrameworkElement calendarPopup
                    })
                    throw new InvalidOperationException("Daily Usage calendar popup was not created.");
                await CaptureVisualAsync(calendarPopup, Path.Combine(output, "usage-calendar-" + theme + ".png"),
                    1, cancellationToken);
                if (calendarPopup is System.Windows.Controls.Calendar calendar)
                {
                    calendar.DisplayMode = CalendarMode.Year;
                    await CaptureVisualAsync(calendarPopup, Path.Combine(output, "usage-calendar-years-" + theme + ".png"),
                        1, cancellationToken);
                    calendar.DisplayMode = CalendarMode.Month;
                }
            }
            finally
            {
                picker.IsDropDownOpen = false;
            }

            view.ArchiveScope.SelectedIndex = 2;
            fixture.RefreshVisiblePresentation();
            if (fixture.CurrentUsageFrame().Apps.Sum(a => a.CpuTicks) <= day.Apps.Sum(a => a.CpuTicks))
                throw new InvalidOperationException("Weekly Usage must include the previous day's observations.");
            await CaptureServiceWindowAsync(fixture, Path.Combine(output, "usage-week-" + theme + ".png"),
                cancellationToken);

            view.ArchiveScope.SelectedIndex = 3;
            fixture.RefreshVisiblePresentation();
            await CaptureServiceWindowAsync(fixture, Path.Combine(output, "usage-month-" + theme + ".png"),
                cancellationToken);
        }

        view.ArchiveScope.SelectedIndex = 2;
        await CaptureNarrowUsageToolbarAsync(fixture, output, cancellationToken);
        await CaptureRollingUsageAsync(fixture, output, cancellationToken);
        view.ArchiveScope.SelectedIndex = 0;
        await CaptureMemoryGrowthAsync(fixture, output, cancellationToken);
    }

    private static async Task CaptureMemoryGrowthAsync(MainWindow fixture, string output,
        CancellationToken cancellationToken)
    {
        var chrome = SavedGrowth(12000, "chrome", "Google Chrome", 420, 38);
        var code = SavedGrowth(12003, "Code", "Visual Studio Code", 610, 6);
        var (theme, culture) = (fixture.Preferences.Theme, Strings.Culture);
        try
        {
            foreach (var (name, language, processes) in new (string, string, MemoryGrowth.SavedProcess[])[]
                     { ("Dark", "en", [code, chrome]), ("Light", "de", [code, chrome]), ("Dark", "en", []) })
            {
                fixture.Preferences = fixture.Preferences with { Theme = name };
                fixture.ApplyTheme();
                Strings.SetCulture(CultureInfo.GetCultureInfo(language));
                var growth = MemoryGrowth.Restore(new MemoryGrowth.State(1, processes));
                // Restored processes count once they are seen running.
                growth.Observe(new MonitorSample(DateTimeOffset.UtcNow, 10,
                [
                    .. processes.Select(process => new ProcessUsage(process.ProcessId, process.StartToken, process.Name, 0)
                        { AppName = process.AppName })
                ], 0));
                fixture.SetMemoryGrowthForFixture(growth);
                fixture.RefreshVisiblePresentation();
                var expected = processes.Length == 0 ? "" : Strings.Format(Strings.UsageMemoryGrowth, processes.Length);
                if (fixture.UsageView.Notice.Text != expected)
                    throw new InvalidOperationException("Live Usage must say when memory keeps growing, and only then.");
                var file = $"memory-growth-{(processes.Length == 0 ? "none" : name)}";
                if (processes.Length > 0)
                    await CaptureServiceWindowAsync(fixture, Path.Combine(output, file + "-usage.png"), cancellationToken);
                var details = fixture.CreateMemoryGrowthWindow();
                try
                {
                    details.Show();
                    await CaptureServiceWindowAsync(details, Path.Combine(output, file + ".png"), cancellationToken);
                }
                finally
                {
                    details.Close();
                }
            }
        }
        finally
        {
            Strings.SetCulture(culture);
            fixture.Preferences = fixture.Preferences with { Theme = theme };
            fixture.ApplyTheme();
        }
    }

    private static MemoryGrowth.SavedProcess SavedGrowth(int id, string name, string appName, long mebibytes,
        long perHour) => new(id, id, ProcessLifetimeIdentity.WindowsFileTime, name, appName,
    [
        .. Enumerable.Range(0, 70).Select(hour =>
            new MemoryGrowth.HourlyLow(495_000 + hour, (mebibytes + hour * perHour) * 1024 * 1024))
    ]);

    /// <summary>Seven recorded hours in the last day, five of them in the last 12 hours.</summary>
    private static async Task CaptureRollingUsageAsync(MainWindow fixture, string output,
        CancellationToken cancellationToken)
    {
        var view = fixture.UsageView;
        var end = RollingUsageArchive.CompletedMinuteEnd(DateTimeOffset.UtcNow);
        RollingUsageArchive.Total[] apps =
        [
            new(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "chrome", "Google Chrome",
                60_000_000, 9_000_000, 2.4),
            new(@"C:\ProgramData\Microsoft\Windows Defender\Platform\MsMpEng.exe", "MsMpEng",
                "Antimalware Service Executable", 21_000_000, 40_000_000, null),
            new("System", "System", "", 9_000_000, 14_000_000, null)
        ];
        var minutes = Enumerable.Range(0, 24 * 60).Select(index => end.AddMinutes(index - 24 * 60))
            .Where(start => (end - start).TotalHours is <= 5 or > 13 and <= 15)
            .Select(start => new RollingUsageArchive.Minute(start, 60, false, apps)).ToArray();
        var path = Path.Combine(output, "rolling-fixture.json.gz");
        await RollingUsageArchive.SaveAsync(path, new RollingUsageArchive.State(1, end, minutes));
        fixture.RollingUsageForFixture = await RollingUsageArchive.LoadAsync(path, cancellationToken);

        var culture = Strings.Culture;
        var (width, theme) = (fixture.Width, fixture.Preferences.Theme);
        try
        {
            foreach (var (scope, name, language, narrow) in new[]
                     { (4, "Dark", "en", false), (5, "Light", "en", false), (5, "Dark", "de", true) })
            {
                fixture.Preferences = fixture.Preferences with { Theme = name };
                fixture.ApplyTheme();
                fixture.Width = narrow ? fixture.MinWidth : width;
                fixture.UpdateLayout();
                Strings.SetCulture(CultureInfo.GetCultureInfo(language));
                view.ArchiveScope.SelectedIndex = scope;
                fixture.RefreshVisiblePresentation();
                var frame = fixture.CurrentUsageFrame();
                if (!frame.Rolling || frame.Apps.Count < 3 || view.ResetUsage.IsEnabled ||
                    view.ArchiveDateHost.Visibility != Visibility.Collapsed ||
                    view.NotAttributedCpu.Text != Strings.MissingReading ||
                    frame.Apps.Single(app => app.Name == "chrome") is not { IsApp: true, ImagePath.Length: > 0 })
                    throw new InvalidOperationException(
                        "Trailing Usage must show saved minutes with app details and leave unsaved totals unknown.");
                await CaptureServiceWindowAsync(fixture,
                    Path.Combine(output, $"usage-rolling-{view.RollingHours}-{name}-{language}.png"), cancellationToken);
            }
        }
        finally
        {
            Strings.SetCulture(culture);
            fixture.Preferences = fixture.Preferences with { Theme = theme };
            fixture.ApplyTheme();
            fixture.Width = width;
        }
    }

    private static async Task CaptureNarrowUsageToolbarAsync(MainWindow fixture, string output,
        CancellationToken cancellationToken)
    {
        var view = fixture.UsageView;
        var width = fixture.Width;
        var culture = Strings.Culture;
        var sort = view.Sort.SelectedIndex;
        try
        {
            fixture.Width = fixture.MinWidth;
            view.Sort.SelectedIndex = (int)UsageSort.LastActive;
            foreach (var language in new[] { "en", "ru", "de" })
            {
                Strings.SetCulture(CultureInfo.GetCultureInfo(language));
                await CaptureServiceWindowAsync(fixture, Path.Combine(output, $"usage-week-narrow-{language}.png"),
                    cancellationToken);

                FrameworkElement[] controls =
                [
                    view.Sort, view.AppsOnly, view.CopyUsage, view.ResetUsage, view.ArchiveScope, view.ArchiveDateHost
                ];
                var bounds = controls.Select(control =>
                    control.TransformToAncestor(view).TransformBounds(new Rect(control.RenderSize))).ToArray();
                var center = bounds[0].Top + bounds[0].Height / 2;
                if (bounds.Any(rect => rect.Width <= 0 || rect.Left < 0 || rect.Right > view.ActualWidth + 0.5 ||
                                       Math.Abs(rect.Top + rect.Height / 2 - center) > 0.5))
                    throw new InvalidOperationException(
                        $"Usage controls and date picker must fit on one row in {language}.");
            }
        }
        finally
        {
            Strings.SetCulture(culture);
            view.Sort.SelectedIndex = sort;
            fixture.Width = width;
        }
    }
}
