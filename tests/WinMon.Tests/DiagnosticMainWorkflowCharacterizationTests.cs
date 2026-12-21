using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Diagnostics;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [Category("Integration")]
    [SetCulture("en-US")]
    public void MainDiagnosticPreservesAdvancingSyntheticRecordingAndItsCompleteSmokeReport()
    {
        using var scope = new AutoCaptureDiagnosticScope(_directory,
            window => window.Title == "Owned metric capture diagnostic fixture");
        using var fixture = new ActionDrawerDiagnostic(_directory);
        InstallDesignActionStyles();
        InstallMainDiagnosticTooltipStyle();
        var window = fixture.Window;
        typeof(MainWindow).GetField("_preferencesLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, true);
        window.Width = 1400;
        window.UpdateLayout();
        var originalWindows = Application.Current.Windows.Cast<Window>().ToArray();
        using var recording = new MainDiagnosticRecording(window);
        var clock = new DiagnosticClock();
        var featureCalls = 0;
        var designCalls = 0;
        var chartCalls = 0;
        var featureStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishFeature = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            scope.Run(async (output, token) =>
            {
                var diagnostics = new WindowDiagnostics(window, clock)
                {
                    DiagnosticRecording = recording.Session,
                    // Four recording intervals: a sampler blocked by the UI would still leave a one-second gap.
                    UiStallDuration = TimeSpan.FromSeconds(1),
                    MainFeatureDiagnostics = async (featureOutput, featureToken) =>
                    {
                        featureCalls++;
                        Assert.That(featureOutput, Is.EqualTo(output));
                        Assert.That(featureToken, Is.EqualTo(token));
                        Assert.That(File.Exists(Path.Combine(output, "smoke.json")), Is.False);
                        featureStarted.TrySetResult();
                        await finishFeature.Task.WaitAsync(featureToken);
                        await File.WriteAllTextAsync(Path.Combine(featureOutput, "features.json"),
                            """{"FixtureReport":true}""", featureToken);
                    },
                    // DesignDiagnosticPreservesChartsReportsSelectionsAndOriginalWindowLifetime covers the fixture itself.
                    MainDesignFixture = (designOutput, designToken) =>
                    {
                        designCalls++;
                        Assert.That(designOutput, Is.EqualTo(output));
                        Assert.That(designToken, Is.EqualTo(token));
                        Assert.That(File.Exists(Path.Combine(output, "smoke.json")), Is.False);
                        return Task.CompletedTask;
                    },
                    // ChartsWorkflowDiagnosticPreservesSamplesAndExercisesChoicesFocusAndGermanLegend covers the charts.
                    MainChartDiagnostics = (chartOutput, chartToken) =>
                    {
                        chartCalls++;
                        Assert.That(chartOutput, Is.EqualTo(output));
                        Assert.That(chartToken, Is.EqualTo(token));
                        Assert.That(featureCalls, Is.Zero);
                        return Task.CompletedTask;
                    }
                };
                var diagnostic = diagnostics.CaptureDiagnosticAsync(output, token);
                await recording.WaitForSampleAsync(() => recording.Session.History.Samples.Count >= 3 &&
                                                         window.Session.History.Samples.Count >= 3, token);
                clock.Advance(TimeSpan.FromSeconds(8));
                await WaitForDiagnosticDelayAsync(diagnostic, clock, TimeSpan.FromSeconds(2), token);
                var selected = window.SelectedSample;
                Assert.That(selected, Is.Not.Null);
                var lastPublished = recording.Session.History.Latest;
                await recording.WaitForSampleAsync(() =>
                    !ReferenceEquals(recording.Session.History.Latest, lastPublished) &&
                    !ReferenceEquals(window.Session.History.Latest, selected), token);
                clock.Advance(TimeSpan.FromSeconds(2));
                if (await Task.WhenAny(featureStarted.Task, diagnostic) == diagnostic) await diagnostic;
                Assert.That(featureStarted.Task.IsCompletedSuccessfully, Is.True);
                Assert.That(File.Exists(Path.Combine(output, "disks.json")), Is.False);
                finishFeature.TrySetResult();
                var disk = DriveDiskDiagnosticWaitsAsync(diagnostic, window, clock, recording, token);
                await WaitForDiagnosticDelayAsync(diagnostic, clock, TimeSpan.FromSeconds(15), token);
                Assert.That(File.Exists(Path.Combine(output, "smoke.json")), Is.False);
                clock.Advance(TimeSpan.FromSeconds(15));
                await Task.WhenAll(diagnostic, disk);
            });
            using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "smoke.json")));
            foreach (var name in new[]
                     {
                         "ProcessGpuRanking", "SeriesToggle", "ProcessCountChoicesLiveAndHistorical",
                         "ProcessListScrollAtMinimumSize", "IntegratedTitleBarHitTesting", "ToolTipDarkAndLight",
                         "HistoricalResourceValues", "ChartRangeAndWideLayout", "HistoricalSelection",
                         "SelectionExpiry",
                         "PauseResumeWithGap", "ReturnToLive", "HiddenRecordingAndRestore",
                         "MinimizedRecordingAndRestore"
                     })
                Assert.That(report.RootElement.GetProperty(name).GetBoolean(), Is.True, name);
            Assert.Multiple(() =>
            {
                Assert.That(report.RootElement.GetProperty("NativeSamples").GetInt32(), Is.GreaterThan(3));
                Assert.That(report.RootElement.GetProperty("LastTotalCpu").GetDouble(), Is.EqualTo(7));
                Assert.That(report.RootElement.GetProperty("QuietObservationSeconds").GetDouble(), Is.EqualTo(15));
                Assert.That(window.SelectedSample, Is.Null);
                Assert.That(window.Preferences.Theme, Is.EqualTo("Light"));
                Assert.That(window.WindowState, Is.EqualTo(WindowState.Normal));
                Assert.That(window.IsVisible, Is.True);
                Assert.That(window.SamplingTask, Is.Null, "The Windows sampler must never start.");
                Assert.That(window.Session.HasLiveSample, Is.False, "The window receives explicit synthetic records.");
                Assert.That(recording.Session.HasLiveSample, Is.True,
                    "The owned fake source uses the real sampling queue.");
                Assert.That(recording.BridgeError, Is.Null);
                Assert.That(scope.DispatcherError, Is.Null);
                Assert.That(scope.TimedOut, Is.False);
            });
            foreach (var name in new[]
                         { "features.json", "disks.json", "light.png", "range-wide-200.png" })
                Assert.That(File.Exists(Path.Combine(_directory, name)), Is.True, name);
            Assert.That(featureCalls, Is.EqualTo(1));
            Assert.That(designCalls, Is.EqualTo(1));
            Assert.That(chartCalls, Is.EqualTo(1));
            using var feature = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "features.json")));
            Assert.That(feature.RootElement.GetProperty("FixtureReport").GetBoolean(), Is.True);
            var images = Directory.GetFiles(_directory, "*.png");
            Assert.That(images.Length, Is.GreaterThan(30));
            foreach (var path in images)
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);
                Assert.That(image.PixelWidth, Is.GreaterThan(0));
                Assert.That(image.PixelHeight, Is.GreaterThan(0));
            }
        }
        finally
        {
            recording.Dispose();
            CloseCompactOwnedFixtures(originalWindows);
        }

        Assert.That(recording.SourceDisposed, Is.True);
    }

    [TestCase("null")]
    [TestCase("empty")]
    [TestCase("whitespace")]
    [TestCase("file")]
    [Category("Integration")]
    public void MainDiagnosticInvalidOutputFailsBeforeChangingItsWindow(string kind)
    {
        using var ui = new UpdateUi(_directory, true);
        Directory.CreateDirectory(_directory);
        var path = kind == "null" ? null :
            kind == "empty" ? "" :
            kind == "whitespace" ? " \t" : Path.Combine(_directory, "owned-output");
        if (kind == "file") File.WriteAllText(path!, "owned smoke output sentinel");
        var preferences = ui.Window.Preferences;
        var operation = () =>
            FinishWindowCheck(new WindowDiagnostics(ui.Window).CaptureDiagnosticAsync(path!, default));
        if (kind == "null")
        {
            Assert.Throws<ArgumentNullException>(operation);
        }
        else if (kind is "empty" or "whitespace")
        {
            Assert.Throws<ArgumentException>(operation);
        }
        else
        {
            Assert.Throws<IOException>(operation);
            Assert.That(File.ReadAllText(path!), Is.EqualTo("owned smoke output sentinel"));
        }

        Assert.That(ui.Window.Preferences, Is.SameAs(preferences));
        Assert.That(ui.Window.SelectedSample, Is.Null);
        Assert.That(ui.Window.SamplingTask, Is.Null);
        Assert.That(Directory.GetFiles(_directory, "*.png"), Is.Empty);
    }

    [Test]
    [Category("Integration")]
    public void MainDiagnosticPreCancellationCreatesItsOutputAndRetainsTheCallerTokenAndSelection()
    {
        using var fixture = new MetricCaptureDiagnostic(_directory);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var window = fixture.Window;
        var selected = window.Session.History.Latest;
        window.SelectedSample = selected;
        window.RefreshVisiblePresentation();
        var path = Path.Combine(_directory, "owned-cancelled-output");
        var error = Assert.Catch<OperationCanceledException>(() => FinishWindowCheck(
            new WindowDiagnostics(window).CaptureDiagnosticAsync(path, stop.Token)));
        Assert.That(error, Is.TypeOf<TaskCanceledException>());
        Assert.That(error!.CancellationToken, Is.EqualTo(stop.Token));
        Assert.That(Directory.Exists(path), Is.True);
        Assert.That(Directory.GetFiles(path), Is.Empty);
        Assert.That(window.SelectedSample, Is.SameAs(selected));
        Assert.That(window.SamplingTask, Is.Null);
        Assert.That(window.Width, Is.EqualTo(1000));
    }

    [TestCase(0, false)]
    [TestCase(2, false)]
    [TestCase(3, true)]
    [Category("Integration")]
    public void MainDiagnosticRejectsEmptyShortOrUnavailableCpuRecordingAfterItsOriginalWait(int count, bool missingCpu)
    {
        using var ui = new UpdateUi(_directory, true);
        for (var i = 0; i < count; i++)
            ui.Window.Session.Record(new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(i),
                missingCpu && i == count - 1 ? null : 7d, [], 0));
        var clock = new DiagnosticClock();
        using var stop = new CancellationTokenSource();
        var diagnostic = new WindowDiagnostics(ui.Window, clock).CaptureDiagnosticAsync(_directory, stop.Token);
        InvalidOperationException error;
        try
        {
            FinishWindowCheck(WaitForDiagnosticDelayAsync(diagnostic, clock, TimeSpan.FromSeconds(8), stop.Token));
            clock.Advance(TimeSpan.FromMilliseconds(7999));
            Assert.That(diagnostic.IsCompleted, Is.False);
            clock.Advance(TimeSpan.FromMilliseconds(1));
            error = Assert.Throws<InvalidOperationException>(() => FinishWindowCheck(diagnostic))!;
        }
        finally
        {
            stop.Cancel();
        }

        Assert.That(error.Message, Is.EqualTo("Native CPU samples did not arrive in the live window."));
        Assert.That(ui.Window.Session.History.Samples, Has.Count.EqualTo(count));
        Assert.That(ui.Window.SelectedSample, Is.Null);
        Assert.That(ui.Window.SamplingTask, Is.Null);
        Assert.That(Directory.Exists(_directory), Is.True);
        Assert.That(Directory.GetFiles(_directory), Is.Empty);
    }

    [Test]
    [Category("Integration")]
    public void MainDiagnosticAcceptsExactlyThreeSamplesButRejectsNonAdvancingRecordingAndRetainsTheSnapshot()
    {
        using var scope = new AutoCaptureDiagnosticScope(_directory,
            candidate => candidate.Title == "Owned metric capture diagnostic fixture");
        using var fixture = new MetricCaptureDiagnostic(_directory);
        var window = fixture.Window;
        typeof(MainWindow).GetField("_preferencesLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, true);
        for (var i = 1; i < 3; i++)
            window.Session.Record(new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(i), 7, [], 0));
        window.RefreshVisiblePresentation();
        var latest = window.Session.History.Latest;
        var clock = new DiagnosticClock();
        var error = Assert.Throws<InvalidOperationException>(() => scope.Run(async (output, token) =>
        {
            var diagnostic = new WindowDiagnostics(window, clock).CaptureDiagnosticAsync(output, token);
            clock.Advance(TimeSpan.FromSeconds(8));
            await WaitForDiagnosticDelayAsync(diagnostic, clock, TimeSpan.FromSeconds(2), token);
            Assert.That(window.SelectedSample, Is.SameAs(latest));
            clock.Advance(TimeSpan.FromSeconds(2));
            await diagnostic;
        }));
        Assert.That(error!.Message, Is.EqualTo("Recording must advance while the snapshot stays fixed."));
        Assert.That(window.Session.History.Samples, Has.Count.EqualTo(3));
        Assert.That(window.SelectedSample, Is.SameAs(latest));
        Assert.That(window.ChartViewButton.Content, Is.EqualTo(Strings.ReturnToLive));
        Assert.That(window.SamplingTask, Is.Null);
        Assert.That(Directory.GetFiles(_directory), Is.Empty);
    }

    private static async Task WaitForDiagnosticDelayAsync(Task diagnostic, DiagnosticClock clock, TimeSpan duration,
        CancellationToken cancellationToken, int count = 1)
    {
        var delay = clock.WaitForDelayAsync(duration, cancellationToken, count);
        if (await Task.WhenAny(delay, diagnostic) == diagnostic)
        {
            await diagnostic;
            Assert.Fail($"The diagnostic completed before scheduling {count} delay(s) of {duration}.");
        }

        await delay;
    }

    private static void InstallMainDiagnosticTooltipStyle()
    {
        var document = XDocument.Load(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "Fixtures", "DiagnosticPins", "App.xaml.xml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var tooltip = document.Root!.Element(presentation + "Application.Resources")!.Elements(presentation + "Style")
            .Single(style => (string?)style.Attribute("TargetType") == "ToolTip");
        var dictionary = new XElement(presentation + "ResourceDictionary",
            new XAttribute(XNamespace.Xmlns + "x", xaml.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "system", "clr-namespace:System;assembly=System.Runtime"),
            new XElement(tooltip));
        var resources = (ResourceDictionary)XamlReader.Parse(dictionary.ToString());
        Application.Current.Resources[typeof(ToolTip)] = resources[typeof(ToolTip)];
    }

    // Independent fake collector; the window's native factory is deliberately never run.
    private sealed class MainDiagnosticRecording : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly SemaphoreSlim? _sampleRequests;
        private readonly Task _run;
        private readonly MainDiagnosticFrameSource _source = new();
        private bool _disposed;
        internal MonitorSession Session { get; }
        internal Exception? BridgeError { get; private set; }
        internal bool SourceDisposed => _source.Disposed;

        internal MainDiagnosticRecording(MainWindow window, bool onDemand = false)
        {
            _sampleRequests = onDemand ? new SemaphoreSlim(0) : null;
            Session = new MonitorSession(() => _source, ReadOptions,
                drain => window.Dispatcher.BeginInvoke(drain, DispatcherPriority.Background),
                // The diagnostic waits on real sample arrivals; a quarter-second cadence keeps them short.
                onDemand ? TimeSpan.FromTicks(1) : TimeSpan.FromMilliseconds(250));
            Session.LiveSampleRecorded += sample =>
            {
                try
                {
                    window.Session.Record(sample, sample);
                    window.RefreshPresentation();
                }
                catch (Exception error)
                {
                    BridgeError = error;
                }
            };
            _run = Session.Run(_stop.Token);

            SamplingOptions ReadOptions()
            {
                _sampleRequests?.Wait(_stop.Token);
                return window.CurrentSamplingOptions();
            }
        }

        internal void RequestSample()
        {
            _sampleRequests?.Release();
        }

        internal async Task WaitForSampleAsync(Func<bool> ready, CancellationToken cancellationToken)
        {
            if (ready()) return;
            var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            void Observe(MonitorSample _)
            {
                if (ready()) arrived.TrySetResult();
            }

            Session.LiveSampleRecorded += Observe;
            try
            {
                await arrived.Task.WaitAsync(cancellationToken);
            }
            finally
            {
                Session.LiveSampleRecorded -= Observe;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Session.Close();
            _stop.Cancel();
            FinishWindowCheck(_run);
            _sampleRequests?.Dispose();
            _stop.Dispose();
        }
    }

    private sealed class MainDiagnosticFrameSource : IFrameSource
    {
        private readonly HashSet<string> _readyDrives = DriveInfo.GetDrives()
            .Where(drive => drive is { IsReady: true, DriveType: DriveType.Fixed })
            .Select(drive => drive.Name.TrimEnd('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);

        internal bool Disposed { get; private set; }

        public CapturedFrame Capture(SamplingOptions options)
        {
            var process = new ProcessUsage(int.MaxValue - 500, 100, "owned drawer process", 3, 1_048_576)
                { HasAppWindow = true, ThreadCount = 7, HandleCount = 11, GpuPercent = 10 };
            return new CapturedFrame(new MonitorSample(DateTimeOffset.UtcNow, 7, [process], 0,
                false, Stopwatch.GetTimestamp())
            {
                LogicalProcessorPercents = [0, 7, 14, 100],
                Resources = new ResourceSample
                {
                    TotalMemoryBytes = 32UL << 30, UsedMemoryBytes = 16UL << 30,
                    CachedBytes = 5UL << 30, StandbyBytes = 3UL << 30, FreeBytes = 1UL << 30,
                    ModifiedBytes = 768UL << 20, CompressionStoreBytes = 1UL << 30, PagingReadsPerSecond = 18.5,
                    ProcessCount = 7, ThreadCount = 70, HandleCount = 700,
                    DiskName = options.PrimaryDrive ?? "C:", DiskActivePercent = 6.4, DiskBytesPerSecond = 900_000,
                    SecondaryDiskName = options.SecondaryDrive ?? "",
                    SecondaryDiskActivePercent =
                        options.SecondaryDrive is { } name && _readyDrives.Contains(name) ? 3.5 : null,
                    GpuPercent = 10, GpuMemoryUsedBytes = 4UL << 30, GpuMemoryTotalBytes = 8UL << 30,
                    NetworkId = "owned", NetworkName = "Owned synthetic network", LinkBitsPerSecond = 1_000_000_000,
                    ReceiveBytesPerSecond = 955_000, SendBytesPerSecond = 150_000
                }
            });
        }

        public void Reset()
        {
        }

        public void Dispose()
        {
            Disposed = true;
        }
    }
}
