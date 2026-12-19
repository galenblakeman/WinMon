using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using MonCore.Monitoring;
using WinMon.Controls;
using Path = System.Windows.Shapes.Path;

// ReSharper disable StringLiteralTypo

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    private void ValidateProcessToolbar()
    {
        const double tolerance = 0.50000001; // Half a DIP plus transform rounding.
        var toolbar = window.Processes.ProcessToolbarGrid;
        var previous = new List<Rect>();
        foreach (var control in new FrameworkElement[]
                 {
                     window.Processes.ProcessRankingControls, window.Processes.AppsOnlyCheckBox,
                     window.Processes.PinnedOnlyCheckBox, window.Processes.ProcessGroupingControls
                 })
        {
            var bounds = control.TransformToAncestor(toolbar).TransformBounds(new Rect(control.RenderSize));
            if (bounds.Left < -tolerance || bounds.Right > toolbar.ActualWidth + tolerance ||
                bounds.Top < -tolerance || bounds.Bottom > toolbar.ActualHeight + tolerance ||
                previous.Any(other => Rect.Intersect(bounds, other) is
                    { IsEmpty: false, Width: > tolerance, Height: > tolerance }))
                throw new InvalidOperationException(
                    $"Process toolbar control {control.Name} overlaps or clips at width {toolbar.ActualWidth}.");
            previous.Add(bounds);
        }
    }

    internal static async Task CapturePinsFixtureAsync(string output, CancellationToken cancellationToken)
    {
        var fixture = new MainWindow(true);
        var visual = (FrameworkElement)fixture.Content;
        fixture.Wide = true;
        fixture.Preferences = fixture.Preferences with { TopProcessCount = 5, SecondaryDrive = "D:" };
        var code = new ProcessUsage(12003, 3, "Code", 4.7, 840UL * 1_048_576, 3_000_000)
            { AppName = "Visual Studio Code", HasAppWindow = true, GpuPercent = 1.3 };
        var chrome = new ProcessUsage(12000, 1, "chrome", 8.7, 1260UL * 1_048_576, 3_000_000)
            { AppName = "Google Chrome", HasAppWindow = true, GpuPercent = 6.4, ImagePath = @"C:\Apps\chrome.exe" };
        var exited = new ProcessUsage(17420, 7, "WinMon.Performance", 12, 200_000_000, 1234);
        SeedPinsHistory(fixture, code, chrome);
        fixture.Processes.ToggleProcessPin(code, false);
        fixture.Processes.ToggleProcessPin(chrome, false);
        fixture.Processes.ToggleProcessPin(exited, false);
        fixture.ApplyTheme();
        DrawPinsFixture(fixture);
        VerifyInitialPins(fixture, chrome);
        await CaptureVisualAsync(visual,
            System.IO.Path.Combine(output, "pins-dark.png"), 1.254, cancellationToken);
        await CaptureVisualAsync(visual,
            System.IO.Path.Combine(output, "pins-dark-150.png"), 1.5, cancellationToken);
        await VerifyPinFiltersAsync(fixture, chrome, output, cancellationToken);
        VerifyPinnedSnapshot(fixture);
        await CapturePinLayoutsAsync(fixture, output, cancellationToken);
        VerifyRowUnpinsProcess(fixture, code);
        fixture.SnapshotCopiedTimer.Stop();
        await File.WriteAllTextAsync(System.IO.Path.Combine(output, "pins.json"), JsonSerializer.Serialize(new
        {
            StableOrder = true, Deduplicated = true, Exited = true, PinnedOnly = true, Search = true, AppsOnly = true,
            GroupedPins = true, SnapshotCopy = true, RowButtonUnpin = true, Themes = new[] { "Dark", "Light" }
        }), cancellationToken);
    }

    private static void SeedPinsHistory(MainWindow fixture, ProcessUsage code, ProcessUsage chrome)
    {
        var anchor = DateTimeOffset.Now;
        for (var i = 0; i < 120; i++)
        {
            var pulse = Math.Exp(-Math.Pow((i - 92) / 2d, 2));
            fixture.Session.History.Add(new MonitorSample(anchor.AddSeconds(i - 119), 32.8 + 40 * pulse,
            [
                code, chrome,
                new ProcessUsage(12006, 5, "MsMpEng", 3.3, 286UL * 1_048_576, 3_000_000)
                    { AppName = "Antimalware Service Executable", HasAppWindow = false },
                new ProcessUsage(4, 4, "System", 2.3, 84UL * 1_048_576, 80_000) { HasAppWindow = false },
                new ProcessUsage(12004, 8, "Taskmgr", 2, 195UL * 1_048_576, 80_000)
                    { AppName = "Task Manager", HasAppWindow = true },
                new ProcessUsage(12010, 9, "OneDrive", 0.8, 175UL * 1_048_576, 80_000)
                    { AppName = "Microsoft OneDrive", HasAppWindow = true }
            ], 0, MonotonicTimestamp: Stopwatch.Frequency * (i + 1))
            {
                Resources = new ResourceSample
                {
                    UsedMemoryBytes = 23_056_165_683, TotalMemoryBytes = 32UL * 1_073_741_824,
                    DiskName = "C:", DiskActivePercent = 6.4 + 60 * pulse, SecondaryDiskName = "D:",
                    SecondaryDiskActivePercent = 3.5 + 18 * pulse,
                    GpuPercent = 10.5 + 40 * pulse, GpuMemoryUsedBytes = 2_254_857_830,
                    GpuMemoryTotalBytes = 8UL * 1_073_741_824,
                    NetworkName = "Ethernet", LinkBitsPerSecond = 1_000_000_000,
                    ReceiveBytesPerSecond = 955_000 + 10_000_000 * pulse, SendBytesPerSecond = 150_000,
                    CpuClockMhz = 4200
                }
            });
        }
    }

    private static void VerifyInitialPins(MainWindow fixture, ProcessUsage chrome)
    {
        fixture.Processes.PinnedRows[1].RaiseEvent(new MouseButtonEventArgs(
                Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseDownEvent });
        DrawPinsFixture(fixture);
        if (!fixture.Processes.Selection.Contains(chrome, false) ||
            Descendants(fixture.Processes.ProcessActions).OfType<TextBlock>().All(t => t.Text != chrome.Name))
            throw new InvalidOperationException("Clicking a process did not populate the process action bar.");
        VerifyPinAppearance(fixture);
        if (fixture.Processes.PinnedRows.Count != 3 ||
            fixture.Processes.Rows.Count(r => r.Visibility == Visibility.Visible) != 4 ||
            !AutomationProperties.GetName(fixture.Processes.PinnedRows[0])
                .StartsWith("Visual Studio Code", StringComparison.Ordinal) ||
            !AutomationProperties.GetName(fixture.Processes.PinnedRows[2])
                .Contains(Strings.ProcessExited, StringComparison.Ordinal))
            throw new InvalidOperationException("Pinned order, ranking deduplication or exit state failed.");
    }

    private static void VerifyPinAppearance(MainWindow fixture)
    {
        var filledPin = Descendants(fixture.Processes.PinnedRows[0]).OfType<Button>().Single();
        if (fixture.Processes.PinSummary.Visibility != Visibility.Visible ||
            fixture.Processes.PinnedCountLabel.Text != Strings.Format(Strings.PinnedProcessCount, 3) ||
            fixture.Processes.PinSummary.Parent != fixture.Processes.CoverageLabel.Parent)
            throw new InvalidOperationException("Pinned count was not displayed beside CPU coverage.");
        var pinPath = (Path)filledPin.Template.FindName("CaptionIcon", filledPin);
        if (!ButtonIcon.GetFilled(filledPin) || pinPath.Fill is null ||
            !Equals(pinPath.Fill, filledPin.Foreground) ||
            fixture.CpuMetric.DetailLabel.Text != $"{4.2:0.00} GHz" ||
            fixture.NetworkMetric.ValueLabel.Inlines.FirstInline is not Run { Text: var networkText } ||
            !networkText.StartsWith('↓') || !fixture.NetworkMetric.DetailLabel.Text.StartsWith('↑') ||
            fixture.NetworkMetric.DetailLabel.Text.Contains('↓') ||
            fixture.GpuMetric.DetailLabel.Text != Strings.Unavailable ||
            fixture.Processes.MemoryHeader.Text != Strings.Memory)
            throw new InvalidOperationException(
                $"UI presentation failed: filled={ButtonIcon.GetFilled(filledPin)}, fill={pinPath.Fill}, foreground={filledPin.Foreground}, clock={fixture.CpuMetric.DetailLabel.Text}, network={fixture.NetworkMetric.ValueLabel.Text}, memory={fixture.Processes.MemoryHeader.Text}.");
    }

    private static async Task VerifyPinFiltersAsync(MainWindow fixture, ProcessUsage chrome, string output,
        CancellationToken cancellationToken)
    {
        var visual = (FrameworkElement)fixture.Content;
        fixture.Processes.PinnedOnlyCheckBox.IsChecked = true;
        DrawPinsFixture(fixture);
        if (fixture.Processes.Rows.Any(r => r.Visibility == Visibility.Visible) ||
            fixture.Processes.RankedDivider.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Pinned only left ranked rows visible.");
        await CaptureVisualAsync(visual, System.IO.Path.Combine(output, "pins-only.png"), 1, cancellationToken);
        fixture.ActivitySearchBox.Text = "Code";
        DrawPinsFixture(fixture);
        if (Descendants(fixture.Processes.ProcessActions).OfType<TextBlock>().All(t => t.Text != chrome.Name))
            throw new InvalidOperationException("Filtering a selected process out of the list cleared its action bar.");
        if (fixture.Processes.PinnedRows.Count(r => r.Visibility == Visibility.Visible) != 1)
            throw new InvalidOperationException("Search did not filter pinned rows.");
        fixture.ActivitySearchBox.Clear();
        fixture.Processes.PinnedOnlyCheckBox.IsChecked = false;
        fixture.Processes.AppsOnlyCheckBox.IsChecked = true;
        DrawPinsFixture(fixture);
        if (fixture.Processes.PinnedRows.Count(r => r.Visibility == Visibility.Visible) != 2)
            throw new InvalidOperationException("App Only did not filter pinned rows.");
        VerifyGroupedPin(fixture, chrome);
    }

    private static void VerifyGroupedPin(MainWindow fixture, ProcessUsage chrome)
    {
        fixture.Processes.AppsOnlyCheckBox.IsChecked = false;
        fixture.Processes.GroupedChip.IsChecked = true;
        DrawPinsFixture(fixture);
        if (fixture.Processes.PinnedRows.Any(r => r.Visibility == Visibility.Visible) ||
            fixture.Processes.PinSummary.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Individual pins leaked into grouped view.");
        fixture.Processes.ToggleProcessPin(chrome, true);
        DrawPinsFixture(fixture);
        if (fixture.Processes.PinnedRows.Count(r => r.Visibility == Visibility.Visible) != 1)
            throw new InvalidOperationException("Grouped pin was not displayed.");
    }

    private static void VerifyPinnedSnapshot(MainWindow fixture)
    {
        fixture.Processes.IndividualChip.IsChecked = true;
        fixture.SelectedSample = fixture.Session.History.Samples[^2];
        DrawPinsFixture(fixture);
        string? copied = null;
        fixture.CopySnapshot(text => copied = text);
        if (fixture.SnapshotReport is not { Grouped: true, TopCount: 10 } report ||
            report.Processes.Count > 10 || copied is null ||
            copied.Contains(Strings.ProcessNotRecorded, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Capture must use top 10 executable groups without extra stale pins.");
        fixture.SelectedSample = null;
    }

    private static async Task CapturePinLayoutsAsync(MainWindow fixture, string output,
        CancellationToken cancellationToken)
    {
        var visual = (FrameworkElement)fixture.Content;
        fixture.Preferences = fixture.Preferences with { Theme = "Light" };
        fixture.ApplyTheme();
        DrawPinsFixture(fixture);
        await CaptureVisualAsync(visual, System.IO.Path.Combine(output, "pins-light.png"), 1.254, cancellationToken);
        fixture.Preferences = fixture.Preferences with { Theme = "Dark" };
        fixture.ApplyTheme();
        DrawPinsFixture(fixture, 836, 840);
        await CaptureVisualAsync(visual, System.IO.Path.Combine(output, "pins-minimum.png"), 1, cancellationToken);
        var initialChartHeight = fixture.ChartAreaRow.Height;
        var initialProcessHeight = fixture.ProcessesAreaRow.Height;
        var chartHeight = fixture.ChartAreaRow.ActualHeight;
        var processHeight = fixture.ProcessesAreaRow.ActualHeight;
        DragPinsDivider(fixture, -40);
        if (Math.Abs(fixture.ChartAreaRow.ActualHeight - (chartHeight - 40)) > 1 ||
            Math.Abs(fixture.ProcessesAreaRow.ActualHeight - (processHeight + 40)) > 1)
            throw new InvalidOperationException("Dragging the divider did not redistribute chart and process height.");
        DragPinsDivider(fixture, -10_000);
        if (Math.Abs(fixture.ChartAreaRow.ActualHeight - fixture.ChartAreaRow.MinHeight) > 1)
            throw new InvalidOperationException("The divider did not protect the chart minimum height.");
        await CaptureVisualAsync(visual, System.IO.Path.Combine(output, "divider-chart-minimum.png"), 1,
            cancellationToken);
        DragPinsDivider(fixture, 10_000);
        if (Math.Abs(fixture.ProcessesAreaRow.ActualHeight - 200) > 1 ||
            fixture.Processes.ProcessScroll.ActualHeight < 108)
            throw new InvalidOperationException(
                "The divider did not protect the process section and scrolling list minimums.");
        await CaptureVisualAsync(visual, System.IO.Path.Combine(output, "divider-process-minimum.png"), 1,
            cancellationToken);
        fixture.ChartAreaRow.Height = initialChartHeight;
        fixture.ProcessesAreaRow.Height = initialProcessHeight;
        DrawPinsFixture(fixture, 836, 840);
    }

    private static void VerifyRowUnpinsProcess(MainWindow fixture, ProcessUsage code)
    {
        // Invoke the real row button; the row can change position after this click.
        var pinButton = Descendants(fixture.Processes.PinnedRows[0]).OfType<Button>().Single();
        pinButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        DrawPinsFixture(fixture);
        if (fixture.Processes.Pins.Contains(code, false) ||
            fixture.Processes.PinnedRows.Count(r => r.Visibility == Visibility.Visible) != 2)
            throw new InvalidOperationException("The row button did not unpin its process.");
    }

    private static void DragPinsDivider(MainWindow fixture, double delta)
    {
        fixture.ChartProcessDivider.RaiseEvent(new DragStartedEventArgs(0, 0)
            { RoutedEvent = Thumb.DragStartedEvent });
        fixture.ChartProcessDivider.RaiseEvent(new DragDeltaEventArgs(0, delta)
            { RoutedEvent = Thumb.DragDeltaEvent });
        fixture.ChartProcessDivider.RaiseEvent(new DragCompletedEventArgs(0, delta, false)
            { RoutedEvent = Thumb.DragCompletedEvent });
        DrawPinsFixture(fixture, 836, 840);
    }

    private static void DrawPinsFixture(MainWindow fixture, double width = 1000, double height = 1000)
    {
        var visual = (FrameworkElement)fixture.Content;
        fixture.RefreshVisiblePresentation();
        visual.Measure(new Size(width, height));
        visual.Arrange(new Rect(0, 0, width, height));
        visual.UpdateLayout();
        new WindowDiagnostics(fixture).ValidateProcessToolbar();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
