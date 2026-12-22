using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    private async Task CaptureHistorySidebarContentAsync(FlightRecorderWindow recorder, string path,
        CancellationToken cancellationToken)
    {
        var content = (FrameworkElement)recorder.Content;
        content.UpdateLayout();
        await content.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken);
        if (!ShouldCaptureGalleryImage(path)) return;
        // A visual brush isolates the client content from the root's margin and desktop occlusion.
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(new VisualBrush(content)
                {
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(content.Margin.Left, content.Margin.Top, content.ActualWidth,
                        content.ActualHeight)
                }, null,
                new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        }

        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),
            (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        await WritePngAsync(bitmap, path, cancellationToken);
    }

    private async Task CaptureFlightRecorderAsync(MainWindow fixture, string output,
        CancellationToken cancellationToken)
    {
        fixture.FlightRecorderEventReader = (start, end, _) => Task.FromResult(new IncidentEventResult(
            [
                new IncidentEvent(
                    IncidentTimeline.Peak(fixture.Session.History.Samples, CaptureMetric.Cpu)?.Timestamp ?? start,
                    "Application Error", 1000, IncidentEventLevel.Error,
                    "Synthetic diagnostic crash", CrashSignature: new(CrashKind.Crash, "fixture.exe", "1.0",
                        "fixture.dll", "1.0", 0xC0000005, 0x10)),
                new IncidentEvent(end.AddSeconds(10), "Application Hang", 1002, IncidentEventLevel.Error,
                    "Synthetic diagnostic hang", CrashSignature: new(CrashKind.Hang, "fixture-hang.exe", "1.0"))
            ],
            [
                new IncidentEventLogCoverage("Application", IncidentEventCoverageStatus.Complete),
                new IncidentEventLogCoverage("System", IncidentEventCoverageStatus.Unreadable)
            ], true));
        fixture.FlightRecorderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var recorder = fixture.OwnedWindows.OfType<FlightRecorderWindow>().Single();
        try
        {
            await VerifyFlightRecorderNavigationAsync(fixture, recorder);
            var incoming = VerifyFlightRecorderRefresh(fixture, recorder);
            await VerifyFlightRecorderIncidentAsync(recorder, incoming, output);
            await CaptureFlightRecorderLayoutsAsync(fixture, recorder, output, cancellationToken);
            recorder.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (recorder.Source.Text.Length != 0 || recorder.Metric.SelectedIndex != 4 ||
                !fixture.Session.History.Samples.Any(sample => ReferenceEquals(sample, recorder.Selection)))
                throw new InvalidOperationException(
                    "Refresh must leave the loaded incident and return to retained live history.");
        }
        finally
        {
            recorder.Close();
            fixture.FlightRecorderEventReader = null;
        }

        VerifyHistorySidebarPreference(fixture);
        await CaptureRecentBackfillAsync(fixture, output, cancellationToken);

        await CaptureHangOnlyFlightRecorderAsync(fixture, output, cancellationToken);
        await CaptureEmptyFlightRecorderAsync(fixture, output, cancellationToken);
        await CaptureLifecycleFlightRecorderAsync(fixture, output, cancellationToken);
        await CaptureReliabilityAsync(fixture, output, cancellationToken);
    }

    private async Task CaptureReliabilityAsync(MainWindow fixture, string output, CancellationToken cancellationToken)
    {
        var culture = Strings.Culture;
        var preferences = fixture.Preferences;
        fixture.ReliabilityReaderForFixture = ReliabilityFixture;
        fixture.FlightRecorderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var recorder = fixture.OwnedWindows.OfType<FlightRecorderWindow>().Single();
        try
        {
            recorder.HistoryMode.SelectedIndex = 3;
            await WaitForReliabilityAsync(recorder, 6, cancellationToken);
            foreach (var (theme, width, name) in new[]
                     { ("Dark", 1000, "en"), ("Light", 1000, "en"), ("Dark", 620, "de"), ("Light", 620, "de") })
            {
                fixture.Preferences = fixture.Preferences with { Theme = theme };
                fixture.ApplyTheme();
                WindowTheme.Apply(recorder);
                recorder.Width = width;
                recorder.Height = width == 620 ? 540 : 760;
                recorder.UpdateLayout();
                Strings.SetCulture(name == "de" ? CultureInfo.GetCultureInfo(name) : culture);
                recorder.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForReliabilityAsync(recorder, 6, cancellationToken);

                recorder.UpdateLayout();
                await CaptureGalleryWindowAsync(recorder,
                    Path.Combine(output, $"reliability-{theme.ToLowerInvariant()}-{width}-{name}.png"),
                    cancellationToken);
            }

            Strings.SetCulture(culture);
            recorder.ReliabilityRange.SelectedIndex = 1;
            await WaitForReliabilityAsync(recorder, 7, cancellationToken);
            if (recorder.ReliabilityCoverage.Text.Split(Environment.NewLine).Length != 1 ||
                recorder.ReliabilityCoverage.Text == Strings.ReliabilityCovered)
                throw new InvalidOperationException("The 30-day list must say which log does not reach back far enough.");
            await CaptureGalleryWindowAsync(recorder, Path.Combine(output, "reliability-30-days.png"),
                cancellationToken);
        }
        finally
        {
            Strings.SetCulture(culture);
            fixture.ReliabilityReaderForFixture = null;
            recorder.Close();
            fixture.Preferences = preferences;
            fixture.ApplyTheme();
        }
    }

    private static async Task WaitForReliabilityAsync(FlightRecorderWindow recorder, int rows,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (recorder.ReliabilityList.Items.Count != rows) await Task.Delay(15, timeout.Token);
    }

    private static ReliabilityEventResult ReliabilityFixture(DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        IncidentEvent[] application =
        [
            new(end.AddHours(-2), "Application Error", 1000, IncidentEventLevel.Error, "",
                CrashSignature: new(CrashKind.Crash, "ExampleEditor.exe", "4.2.0", "render.dll", "4.2.0", 0xC0000005,
                    0x10)),
            new(end.AddHours(-9), "Application Hang", 1002, IncidentEventLevel.Error, "",
                CrashSignature: new(CrashKind.Hang, "ExamplePlayer.exe", "1.8")),
            new(end.AddDays(-20), "Application Error", 1000, IncidentEventLevel.Error, "",
                CrashSignature: new(CrashKind.Crash, "ExampleSync.exe", "2.0", "ucrtbase.dll", "10.0", 0xC0000409, 0x20))
        ];
        IncidentEvent[] system =
        [
            new(end.AddDays(-1), "Microsoft-Windows-Kernel-Power", 41, IncidentEventLevel.Error, "Rebooted"),
            new(end.AddDays(-1).AddSeconds(8), "EventLog", 6008, IncidentEventLevel.Error,
                "The previous system shutdown at 3:12:40 AM was unexpected."),
            new(end.AddDays(-2), "disk", 153, IncidentEventLevel.Warning,
                "The IO operation at logical block address 0x1f40 for Disk 1 was retried."),
            new(end.AddDays(-3), "disk", 7, IncidentEventLevel.Error, "The device, Disk 1, has a bad block."),
            new(end.AddDays(-4), "Ntfs", 55, IncidentEventLevel.Error,
                "A corruption was discovered in the file system structure on volume D:.")
        ];
        var retained = end.AddDays(-12);
        return new(Log("Application", application, end.AddDays(-90)), Log("System", system, retained));

        WindowsLogEventResult Log(string name, IncidentEvent[] events, DateTimeOffset oldest) =>
            new(events.Where(item => item.Timestamp >= start).ToArray(),
                new(name, IncidentEventCoverageStatus.Complete), false, oldest);
    }

    private static void VerifyHistorySidebarPreference(MainWindow fixture)
    {
        var original = fixture.Preferences;
        FlightRecorderWindow? recorder = null;
        try
        {
            fixture.FlightRecorderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            recorder = fixture.OwnedWindows.OfType<FlightRecorderWindow>().Single();
            recorder.ConfigureEventsSidebar(false, 0.75);
            recorder.UpdateLayout();
            recorder.EventsDivider.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
            var ratio = fixture.Preferences.HistoryEventsRatio;
            if (Math.Abs(ratio - 0.75) > 0.01)
                throw new InvalidOperationException("Resizing History events must update its saved width ratio.");
            recorder.EventsToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            recorder.Close();
            fixture.FlightRecorderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            recorder = fixture.OwnedWindows.OfType<FlightRecorderWindow>().Single();
            if (!recorder.EventsCollapsed)
                throw new InvalidOperationException("Reopening History must restore the collapsed events rail.");
            recorder.EventsToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            recorder.UpdateLayout();
            if (Math.Abs(recorder.EventsColumn.ActualWidth / recorder.HistoryDetailsColumn.ActualWidth - ratio) > 0.01)
                throw new InvalidOperationException("Reopening History must restore its expanded events width.");
        }
        finally
        {
            recorder?.Close();
            fixture.Preferences = original;
        }
    }

    private async Task CaptureHangOnlyFlightRecorderAsync(MainWindow fixture, string output,
        CancellationToken cancellationToken)
    {
        foreach (var theme in new[] { "Dark", "Light" })
        {
            fixture.Preferences = fixture.Preferences with { Theme = theme };
            fixture.ApplyTheme();
            var recorder = new FlightRecorderWindow(fixture.Session.History.Samples, eventReader: (start, _, _) =>
                Task.FromResult(new IncidentEventResult(
                    [
                        new IncidentEvent(start, "Application Hang", 1002, IncidentEventLevel.Error,
                            "Synthetic diagnostic hang",
                            CrashSignature: new(CrashKind.Hang, "fixture-hang.exe", "1.0"))
                    ],
                    [
                        new IncidentEventLogCoverage("Application", IncidentEventCoverageStatus.Complete),
                        new IncidentEventLogCoverage("System", IncidentEventCoverageStatus.Complete)
                    ], false))) { Owner = fixture };
            try
            {
                recorder.Show();
                await Task.Yield();
                if (recorder.CrashSummaryGroups.Count != 1 || recorder.Crashes.Items.Count != 1 ||
                    !recorder.Crashes.Items.Cast<object>().Any(item => string.Equals(
                        item.GetType().GetProperty("Failure")?.GetValue(item) as string,
                        Strings.FlightRecorderCrashNotResponding,
                        StringComparison.Ordinal)))
                    throw new InvalidOperationException(
                        "A hang-only history must show one Not responding crash summary.");
                await CaptureGalleryWindowAsync(recorder,
                    Path.Combine(output, $"flight-recorder-hangs-{theme.ToLowerInvariant()}.png"),
                    cancellationToken);
            }
            finally
            {
                recorder.Close();
            }
        }
    }
}
