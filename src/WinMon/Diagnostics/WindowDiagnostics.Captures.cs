// Exact stored layout values and channels returned by Max require exact comparison.
// ReSharper disable CompareOfFloatsByEqualityOperator

using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;

// ReSharper disable StringLiteralTypo

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    /// <summary>
    /// Inject illustrative CPU and disk runs into a fixture window with automatic captures on, then check the
    /// markers, report files, Capture-mode selection, the card banner and the captures menu, and render them.
    /// </summary>
    internal static Task CaptureAutoCaptureDiagnosticsAsync(string output, CancellationToken cancellationToken)
    {
        return CaptureAutoCaptureDiagnosticsAsync(output, cancellationToken, null);
    }

    internal static async Task CaptureAutoCaptureDiagnosticsAsync(string output, CancellationToken cancellationToken,
        Func<string, bool>? captureImage, bool nativeImages = true)
    {
        var reports = Path.Combine(output, "reports");
        var fixture = new MainWindow(true) { Width = 1200, Height = 950 };
        fixture.Loaded -= fixture.OnLoaded;
        fixture.Left = SystemParameters.WorkArea.Left + 20;
        fixture.Top = SystemParameters.WorkArea.Top + 20;
        fixture.Preferences = fixture.Preferences with
        {
            AutoCapture = new AutoCapturePreferences
            {
                Enabled = true, Folder = reports, CooldownMinutes = 1, TraceDiskIo = true,
                Rules =
                [
                    .. CaptureRuleSetting.Defaults.Select(rule => rule.Metric switch
                    {
                        CaptureMetric.Cpu => rule with { Seconds = 5 },
                        CaptureMetric.PrimaryDisk => rule with { Enabled = true, Seconds = 5 },
                        _ => rule
                    })
                ]
            }
        };
        var tracedVolumes = new List<string>();
        fixture.CaptureDiskTrace = async (volume, stop) =>
        {
            tracedVolumes.Add(volume);
            var started = fixture.CaptureMarkers[^1].FiredKey.Timestamp.ToUniversalTime();
            await Task.Delay(Timeout.InfiniteTimeSpan, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            return new IncidentDiskTrace(volume, IncidentDiskTraceStatus.Shortened, started, started.AddSeconds(4),
                32, 2097152, 1, 0, false,
                [new IncidentDiskProcess(9000, 1, "refresh-worker", 20, 524288, 524288)]);
        };
        try
        {
            SeedAutoCaptureScenario(fixture);
            var markers = fixture.CaptureMarkers;
            var files = await VerifyAutoCaptureReportsAsync(markers, reports, cancellationToken);
            var pendingIncident =
                CaptureReports.IncidentPath(markers[1].ReportPath!, markers[1].ReportId.ToString("N"));
            if (File.Exists(pendingIncident))
                throw new InvalidOperationException(
                    "The disk incident must still be collecting its follow-up before shutdown.");
            var gallery = new WindowDiagnostics(fixture)
                { GalleryImageSelection = captureImage, CaptureNativeGalleryImages = nativeImages };
            await gallery.CaptureAutoCaptureToolbarAsync(fixture, output, cancellationToken);
            await gallery.CaptureAutoCaptureMarkersAsync(fixture, markers, output, cancellationToken);
            await gallery.CaptureFlightRecorderAsync(fixture, output, cancellationToken);
            var overflow = await gallery.CaptureAutoCaptureSettingsAsync(fixture, reports, output, cancellationToken);

            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Closed += (_, _) => closed.TrySetResult();
            var delayed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var write = fixture.WriteCaptureForFixtureAsync(markers[0], delayed.Task);
            try
            {
                fixture.Close();
                await Dispatcher.Yield(
                    DispatcherPriority.ApplicationIdle);
                if (closed.Task.IsCompleted)
                    throw new InvalidOperationException("Shutdown must wait for an automatic capture report write.");
                delayed.SetResult(markers[0].ReportPath!);
                await write.WaitAsync(cancellationToken);
                await closed.Task.WaitAsync(cancellationToken);
                if (!File.Exists(pendingIncident))
                    throw new InvalidOperationException("Shutdown must finish the pending disk incident.");
            }
            finally
            {
                delayed.TrySetResult(markers[0].ReportPath!);
            }

            var incidentPath = CaptureReports.IncidentPath(markers[0].ReportPath!, markers[0].ReportId.ToString("N"));
            var reopened = new FlightRecorderWindow([])
            {
                CaptureFolder = () => reports,
                Width = 620,
                Height = 540,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            try
            {
                reopened.Show();
                reopened.HistoryMode.SelectedIndex = 2;
                while (reopened.SavedIncidentStatus.Text == Strings.SavedIncidentsLoading)
                    await Task.Delay(15, cancellationToken);
                if (reopened.SavedIncidentList.Items.Count != 2)
                    throw new InvalidOperationException(
                        "Saved incidents must include both completed bundles from the capture folder.");
                reopened.SavedIncidentList.SelectedItem = reopened.SavedIncidentList.Items
                    .OfType<FlightRecorderWindow.SavedIncidentRow>().Single(row => row.Path == incidentPath);
                while (reopened.SavedIncidentDetail.Text.Length == 0)
                    await Task.Delay(15, cancellationToken);
                if (!reopened.SavedIncidentDetail.Text.Contains(Strings.CPU, StringComparison.Ordinal))
                    throw new InvalidOperationException("The saved incident preview must show the selected trigger.");
                await gallery.CaptureGalleryWindowAsync(reopened, Path.Combine(output, "saved-incidents-minimum.png"),
                    cancellationToken);
                await reopened.OpenSelectedSavedIncidentAsync();
                if (reopened.HistoryMode.SelectedIndex != 0 ||
                    reopened.Selection?.Timestamp != markers[0].FiredKey.Timestamp)
                    throw new InvalidOperationException(
                        "Opening a listed incident must show detailed history at its firing observation.");
                if (reopened.DiskTraceTab.Visibility != Visibility.Collapsed ||
                    !tracedVolumes.SequenceEqual(new[] { "C:" }))
                    throw new InvalidOperationException(
                        "The trace must run only for the disk trigger and its selected volume.");
                await reopened.OpenRecordingAsync(pendingIncident);
                reopened.ConfigureEventsSidebar(true, 0.5);
                reopened.Views.SelectedItem = reopened.DiskTraceTab;
                if (reopened.DiskTraceTab.Visibility != Visibility.Visible ||
                    reopened.DiskTraceProcesses.Items.Count != 1 ||
                    !reopened.DiskTraceSummary.Text.Contains(Strings.Format(Strings.DiskTraceSummary, "C:",
                        markers[1].FiredKey.Timestamp.ToLocalTime(),
                        markers[1].FiredKey.Timestamp.ToLocalTime().AddSeconds(4),
                        20, 32), StringComparison.Ordinal) ||
                    !reopened.DiskTraceCoverage.Text.Contains(Strings.DiskTracePartial, StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        "History must display the saved volume trace and its partial coverage.");
                await gallery.CaptureGalleryWindowAsync(reopened, Path.Combine(output, "disk-trace-minimum.png"),
                    cancellationToken);
            }
            finally
            {
                reopened.Close();
            }

            await File.WriteAllTextAsync(Path.Combine(output, "captures.json"), JsonSerializer.Serialize(new
            {
                Markers = markers.Select(m => new { m.Rule, m.ReportPath, Peak = m.Peak.Timestamp }),
                Reports = files.Select(Path.GetFileName),
                SettingsOverflow = overflow,
                ShutdownWaitedForReport = true
            }, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
        }
        finally
        {
            fixture.CloseForFixture();
        }
    }

    // Diagnostic tests choose which images to write while running the same window workflows.
    internal Func<string, bool>? GalleryImageSelection { get; init; }
    internal bool CaptureNativeGalleryImages { get; init; } = true;

    private bool ShouldCaptureGalleryImage(string path)
    {
        return GalleryImageSelection?.Invoke(Path.GetFileName(path)) ?? true;
    }

    private Task CaptureGalleryWindowAsync(Window target, string path, CancellationToken cancellationToken)
    {
        return ShouldCaptureGalleryImage(path)
            ? CaptureDiagnosticWindowAsync(target, path, cancellationToken)
            : WaitForGalleryLayoutAsync(target, cancellationToken);
    }

    private Task CaptureGalleryVisualAsync(FrameworkElement visual, string path, double scale,
        CancellationToken cancellationToken)
    {
        return ShouldCaptureGalleryImage(path)
            ? CaptureVisualAsync(visual, path, scale, cancellationToken)
            : WaitForGalleryLayoutAsync(visual, cancellationToken);
    }

    private static Task WaitForGalleryLayoutAsync(FrameworkElement visual, CancellationToken cancellationToken)
    {
        visual.UpdateLayout();
        return visual.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken).Task;
    }
}