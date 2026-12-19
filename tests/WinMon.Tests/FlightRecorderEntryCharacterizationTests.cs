using System.Collections;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
[Category("Integration")]
[SetCulture("en-US")]
[SetUICulture("en-US")]
public sealed class FlightRecorderEntryCharacterizationTests
{
    private readonly Dictionary<object, object?> _resources = [];
    private MainWindow _window = null!;
    private readonly List<FlightRecorderWindow> _recorders = [];

    [SetUp]
    public void SetUp()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (DictionaryEntry entry in app.Resources) _resources.Add(entry.Key, entry.Value);
        foreach (var key in new[]
                 {
                     "AlwaysOnTopButton", "TitleActionButton", "ActionBarCollapseButton", "ChartModeSegment",
                     "ActionBarButton", "ActionBarLastButton", "ActivityTab", "CaptionButton", "RangeChip"
                 })
            if (!app.Resources.Contains(key))
                app.Resources[key] = new Style();
        if (!app.Resources.Contains("TitleBarButtonText")) app.Resources["TitleBarButtonText"] = new DataTemplate();
        if (!app.Resources.Contains(typeof(Button))) app.Resources[typeof(Button)] = new Style(typeof(Button));
        _window = new MainWindow(true) { ShowInTaskbar = false };
        _window.Loaded -= _window.OnLoaded;
        _window.ApplyTheme();
        _window.Show();
        Assert.That(_window.SamplingTask, Is.Null, "The owned diagnostic window must not start native sampling.");
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var recorder in _recorders.Where(recorder => recorder.IsVisible).ToArray()) recorder.Close();
        _recorders.Clear();
        if (_window is not null)
        {
            foreach (var view in new FrameworkElement[]
                         { _window.UsageView, _window.Processes, _window.ServiceView, _window.ConnectionView })
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            _window.CloseForFixture();
        }

        var resources = Application.Current.Resources;
        foreach (var key in resources.Keys.Cast<object>().Where(key => !_resources.ContainsKey(key)).ToArray())
            resources.Remove(key);
        foreach (var (key, value) in _resources) resources[key] = value;
        _resources.Clear();
    }

    private FlightRecorderWindow Open()
    {
        _window.FlightRecorderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var recorder = _window.OwnedWindows.OfType<FlightRecorderWindow>().Single();
        if (!_recorders.Contains(recorder)) _recorders.Add(recorder);
        return recorder;
    }

    [Test]
    public void DiagnosticWindowSkipsUpdatingTheInstalledBackgroundService()
    {
        Assert.That(_window.RefreshBackgroundServiceAfterUpdateAsync().IsCompletedSuccessfully, Is.True);
    }

    [Test]
    public void RecentResourceBackfillRendersWithoutProcessAttributionAndKeepsTheClosedPeriodGap()
    {
        var output = System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "recent-backfill-render");
        System.IO.Directory.CreateDirectory(output);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Run(() => new WindowDiagnostics(_window) { CaptureNativeGalleryImages = false }
            .CaptureRecentBackfillAsync(_window, output, timeout.Token));
        var image = System.IO.Path.Combine(output, "flight-recorder-recent-backfill-content.png");
        Assert.That(System.IO.File.Exists(image), Is.True);
        TestContext.AddTestAttachment(image, "Resource-only background history joined to desktop history across a gap.");
    }

    [Test]
    public void StartupCatchupIgnoresTheGapAndPublishesBackfillWithoutReplacingTheLiveSample()
    {
        var now = DateTimeOffset.Now;
        var stamp = Stopwatch.GetTimestamp();
        var gap = new MonitorSample(now.AddSeconds(-3), null, [], 0, false, stamp - 3 * Stopwatch.Frequency)
            { IsGap = true };
        var live = new MonitorSample(now, 50, [], 0, false, stamp) { IntervalSeconds = 1 };
        var backfill = new MonitorSample(now.AddSeconds(-2), 20, [], 0, false, stamp - 2 * Stopwatch.Frequency)
            { ResourceOnly = true, IntervalSeconds = 1 };
        _window.Session.Record(gap);
        _window.Session.Record(live, live);
        _window.SelectedSample = gap;

        var idle = _window.BackgroundRecentCatchupTask;
        _window.QueueBackgroundRecentCatchupForFixture(gap);
        Assert.That(_window.BackgroundRecentCatchupTask, Is.SameAs(idle));
        _window.QueueBackgroundRecentCatchupForFixture(live);
        var scheduled = _window.BackgroundRecentCatchupTask;
        _window.Lifetime.Cancel();
        Assert.That(scheduled, Is.Not.SameAs(idle));
        Run(() => scheduled.WaitAsync(TimeSpan.FromSeconds(5)));

        _window.PublishBackgroundRecentCatchupForFixture([backfill]);

        Assert.Multiple(() =>
        {
            Assert.That(_window.SelectedSample, Is.Null);
            Assert.That(_window.Session.History.Samples.Select(sample => sample.Timestamp),
                Is.EqualTo(new[] { backfill.Timestamp, live.Timestamp }));
            Assert.That(_window.Session.LatestFull, Is.SameAs(live));
        });
    }

    [Test]
    public void StartupCatchupRenderReplacesOnlyTheObservedWarmupGap()
    {
        var now = DateTimeOffset.Now;
        var stamp = Stopwatch.GetTimestamp();
        MonitorSample Sample(int seconds, bool machine) => new(now.AddSeconds(seconds), 25 + Math.Abs(seconds % 20),
            machine ? [] : [new ProcessUsage(123, 123, "desktop-worker", 5)], 0, false,
            stamp + seconds * Stopwatch.Frequency)
            { IntervalSeconds = machine ? 2 : 1, ResourceOnly = machine };
        var session = new MonitorSession(() => throw new InvalidOperationException(), () => new(), action => action());
        for (var second = -120; second <= -12; second += 2) session.Record(Sample(second, true));
        session.Record(Sample(-2, false) with { IsGap = true, IntervalSeconds = 0, TotalCpuPercent = null });
        session.Record(Sample(-1, false));
        var latest = Sample(0, false);
        session.Record(latest, latest);
        var recorder = new FlightRecorderWindow(session.History.Samples) { Owner = _window, Width = 1100, Height = 760 };
        try
        {
            recorder.Show();
            Render("before");
            var imported = session.BackfillResourceHistory(
                Enumerable.Range(0, 5).Select(i => Sample(-10 + i * 2, true)).ToArray(), RestartClock.System, now);
            recorder.Update(session.History.Samples);
            recorder.Select(session.History.Samples.ToList().FindIndex(s => s.Timestamp == now.AddSeconds(-4)));
            Render("after");
            Assert.Multiple(() =>
            {
                Assert.That(imported, Is.EqualTo(5));
                Assert.That(recorder.Selection, Is.Not.Null);
                Assert.That(recorder.Selection!.ResourceOnly, Is.True);
                Assert.That(recorder.Processes.Items.Count, Is.Zero);
                Assert.That(session.History.Samples.Any(s => s.IsGap), Is.False);
                Assert.That(session.LatestFull, Is.SameAs(latest));
            });
        }
        finally { recorder.Close(); }

        void Render(string stage)
        {
            recorder.UpdateLayout();
            recorder.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
            var content = (FrameworkElement)recorder.Content;
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),
                (int)Math.Ceiling(content.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            var path = System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, $"startup-catchup-{stage}.png");
            using (var file = System.IO.File.Create(path)) encoder.Save(file);
            TestContext.AddTestAttachment(path, "Startup checkpoint handoff " + stage);
        }
    }

    [Test]
    public void SaveButtonOpensAnOwnedRecorderDialogAndCancellingPreservesTheSelection()
    {
        Record(1, 15);
        Record(2, 80);
        _window.FlightRecorderEventReader = (_, _, _) => Task.FromResult(IncidentEventResult.Unknown);
        var recorder = Open();
        recorder.Select(0);
        var selected = recorder.Selection;
        var dialogs = recorder.Dispatcher.InvokeAsync(() =>
        {
            var dialog = recorder.OwnedWindows.OfType<FlightRecorderSaveDialog>().SingleOrDefault();
            if (dialog is null) return false;
            dialog.Close();
            return true;
        }, DispatcherPriority.ApplicationIdle);
        recorder.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(dialogs.Task.IsCompletedSuccessfully && dialogs.Task.Result, Is.True);
        Assert.That(recorder.Selection, Is.SameAs(selected));
        Assert.That(recorder.SaveButton.IsEnabled, Is.True);
    }

    [Test]
    public void GuideOpensAndReusesTheOwnedHistoryWindow()
    {
        Record(1, 15);
        Record(2, 80);
        _window.FlightRecorderEventReader = (_, _, _) => Task.FromResult(IncidentEventResult.Unknown);

        var click = _window.Dispatcher.InvokeAsync(() =>
        {
            var guide = _window.OwnedWindows.OfType<GuideWindow>().Single();
            try
            {
                var article = (StackPanel)((ListBoxItem)guide.GuideTopics.SelectedItem).Tag;
                article.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally
            {
                if (guide.IsVisible) guide.Close();
            }
        }, DispatcherPriority.ApplicationIdle);
        _window.GuideMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(click.Task.IsCompleted, Is.True);
        click.Task.GetAwaiter().GetResult();

        var recorder = _window.OwnedWindows.OfType<FlightRecorderWindow>().Single();
        _recorders.Add(recorder);
        Assert.That(_window.OwnedWindows.OfType<GuideWindow>(), Is.Empty);
        Assert.That(recorder.Owner, Is.SameAs(_window));
        Assert.That(Open(), Is.SameAs(recorder));
    }

    private static MonitorSample Sample(int second, double cpu, int pid = 1)
    {
        return new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(second), cpu,
            [new ProcessUsage(pid, pid * 1000, "p" + pid, cpu)], 0,
            MonotonicTimestamp: (100L + second) * Stopwatch.Frequency) { IntervalSeconds = 1 };
    }

    private MonitorSample Record(int second, double cpu, int pid = 1, bool compacted = false)
    {
        var full = Sample(second, cpu, pid);
        var shown = compacted ? full with { Processes = [], CompactedProcesses = 1 } : full;
        var network = new ProcessNetworkFrame(shown.MonotonicTimestamp, Stopwatch.Frequency,
                ProcessNetworkQuality.Provisional, [new(pid, pid * 1000, 100, 200, 1000, 2000)])
            { Owners = full.Processes };
        _window.Session.Record(shown, full, network: network);
        return shown;
    }

    private static IncidentEventResult Events(DateTimeOffset timestamp, string provider)
    {
        return new IncidentEventResult([new(timestamp, provider, 42, IncidentEventLevel.Warning, provider)],
        [
            new("Application", IncidentEventCoverageStatus.Complete),
            new("System", IncidentEventCoverageStatus.Complete)
        ], false);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EmptyHistoryOpensAnOwnedRecorderWithoutInvokingEitherEventReaderAndCanReopen(bool suppliedReader)
    {
        var probes = 0;
        _window.FlightRecorderEventReader = suppliedReader
            ? (_, _, _) =>
            {
                probes++;
                throw new AssertionException("Empty history must not query any event reader.");
            }
            : null;
        var first = Open();
        Assert.Multiple(() =>
        {
            Assert.That(first.Owner, Is.SameAs(_window));
            Assert.That(first.IsVisible, Is.True);
            Assert.That(first.Selection, Is.Null);
            Assert.That(first.SaveButton.IsEnabled, Is.False);
            Assert.That(first.RefreshButton.IsEnabled, Is.True);
            Assert.That(first.Recording().Observations, Is.Empty);
            Assert.That(first.Recording().WindowsEvents, Is.SameAs(IncidentEventResult.Unknown));
            Assert.That(first.EventReadPending, Is.False);
            Assert.That(probes, Is.Zero);
        });
        first.Close();
        Assert.That(_window.OwnedWindows.OfType<FlightRecorderWindow>(), Is.Empty);
        var second = Open();
        Assert.Multiple(() =>
        {
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(second.Owner, Is.SameAs(_window));
            Assert.That(second.Selection, Is.Null);
            Assert.That(probes, Is.Zero);
        });
    }

    [TestCase(WindowState.Normal)]
    [TestCase(WindowState.Minimized)]
    [TestCase(WindowState.Maximized)]
    public void RepeatedClickReusesTheRecorderRestoresOnlyMinimizedStateAndKeepsItsFrozenHistory(WindowState state)
    {
        var first = Record(0, 20);
        var peak = Record(1, 80);
        var reads = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        var events = Events(peak.Timestamp, "initial reader");
        _window.FlightRecorderEventReader = (start, end, _) =>
        {
            reads.Add((start, end));
            return Task.FromResult(events);
        };
        var recorder = Open();
        Assert.That(recorder.Selection, Is.SameAs(peak));
        recorder.Select(0);
        recorder.WindowState = state;
        Record(2, 99);
        _window.FlightRecorderEventReader = (_, _, _) =>
            throw new AssertionException("Reusing the recorder must not replace or call its reader.");

        var reused = Open();

        Assert.Multiple(() =>
        {
            Assert.That(reused, Is.SameAs(recorder));
            Assert.That(_window.OwnedWindows.OfType<FlightRecorderWindow>().Count(), Is.EqualTo(1));
            Assert.That(recorder.WindowState, Is.EqualTo(state == WindowState.Minimized ? WindowState.Normal : state));
            Assert.That(recorder.Selection, Is.SameAs(first));
            Assert.That(recorder.Recording().Observations.Select(observation => observation.Sample),
                Is.EqualTo(new[] { first, peak }));
            Assert.That(recorder.Recording().WindowsEvents, Is.SameAs(events));
            Assert.That(reads, Is.EqualTo(new[] { (first.Timestamp, peak.Timestamp) }));
        });
    }

    [TestCase(0)]
    [TestCase(1)]
    public void RefreshUsesLatestHistoryFullLifecycleAndNetworkOwnersButPreservesTheSelectedSample(int selected)
    {
        var first = Record(0, 20, 1, true);
        var second = Record(1, 80, 2, true);
        var reads = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        _window.FlightRecorderEventReader = (start, end, _) =>
        {
            reads.Add((start, end));
            return Task.FromResult(Events(end, "range " + reads.Count));
        };
        var recorder = Open();
        recorder.Select(selected);
        var before = recorder.Selection;
        var third = Record(2, 99, 3, true);
        Assert.That(recorder.Recording().Observations, Has.Length.EqualTo(2));

        recorder.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var observations = recorder.Recording().Observations;
        Assert.Multiple(() =>
        {
            Assert.That(recorder.Selection, Is.SameAs(before));
            Assert.That(observations.Select(observation => observation.Sample),
                Is.EqualTo(new[] { first, second, third }));
            Assert.That(observations[1].Started!.Select(process => process.Name), Is.EqualTo(new[] { "p2" }));
            Assert.That(observations[1].Stopped!.Select(process => process.Name), Is.EqualTo(new[] { "p1" }));
            Assert.That(observations[2].Started!.Select(process => process.Name), Is.EqualTo(new[] { "p3" }));
            Assert.That(observations[2].Stopped!.Select(process => process.Name), Is.EqualTo(new[] { "p2" }));
            Assert.That(observations[2].Owners.Single().ProcessId, Is.EqualTo(3));
            Assert.That(observations[2].Network!.Quality, Is.EqualTo(ProcessNetworkQuality.Provisional));
            Assert.That(reads,
                Is.EqualTo(new[] { (first.Timestamp, second.Timestamp), (first.Timestamp, third.Timestamp) }));
            Assert.That(recorder.Recording().WindowsEvents.Events.Single().Provider, Is.EqualTo("range 2"));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public void TrendsAndRetentionNoticeAreFrozenUntilRefreshThenUseTheCurrentArchiveAndPreference(bool keepTrends)
    {
        Record(0, 20);
        _window.FlightRecorderEventReader = (_, _, _) => Task.FromResult(IncidentEventResult.Unknown);
        _window.Preferences = _window.Preferences with { KeepResourceTrends = keepTrends };
        var now = DateTimeOffset.UtcNow;
        var minute =
            new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero).AddMinutes(-2);
        var trend = Sample(0, 30) with { Timestamp = minute.AddSeconds(10) };
        _window.ResourceTrendsForFixture.Add(trend);
        var recorder = Open();
        recorder.HistoryMode.SelectedIndex = 1;
        recorder.SelectTrendMinuteForFixture(minute);
        var initialCoverage = recorder.TrendCoverage.Text;
        var initialSelection = recorder.TrendSelection.Text;
        Assert.Multiple(() =>
        {
            Assert.That(initialCoverage.Contains(Strings.ResourceTrendsOff, StringComparison.Ordinal),
                Is.EqualTo(!keepTrends));
            Assert.That(initialSelection, Does.Contain("30.0%"));
        });
        _window.ResourceTrendsForFixture.Add(trend with
        {
            Timestamp = minute.AddSeconds(11),
            MonotonicTimestamp = trend.MonotonicTimestamp + Stopwatch.Frequency, TotalCpuPercent = 80
        });
        _window.Preferences = _window.Preferences with { KeepResourceTrends = !keepTrends };
        Assert.That(Open(), Is.SameAs(recorder));
        Assert.Multiple(() =>
        {
            Assert.That(recorder.TrendSelection.Text, Is.EqualTo(initialSelection));
            Assert.That(recorder.TrendCoverage.Text, Is.EqualTo(initialCoverage));
        });

        recorder.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Multiple(() =>
        {
            Assert.That(recorder.TrendSelection.Text, Does.Contain("55.0%"));
            Assert.That(recorder.TrendCoverage.Text.Contains(Strings.ResourceTrendsOff, StringComparison.Ordinal),
                Is.EqualTo(keepTrends));
        });
    }

    [Test]
    public void ClosingCancelsPendingReadAndReopeningUsesTheNewReaderWithoutApplyingLateResults()
    {
        Run(async () =>
        {
            var sample = Record(0, 20);
            var pending =
                new TaskCompletionSource<IncidentEventResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken token = default;
            _window.FlightRecorderEventReader = (_, _, cancellation) =>
            {
                token = cancellation;
                return pending.Task;
            };
            var first = Open();
            try
            {
                Assert.That(first.EventReadPending, Is.True);
                first.Close();
                Assert.That(token.IsCancellationRequested, Is.True);
                var currentEvents = Events(sample.Timestamp, "new reader");
                _window.FlightRecorderEventReader = (_, _, _) => Task.FromResult(currentEvents);
                var reopened = Open();
                Assert.That(reopened, Is.Not.SameAs(first));
                pending.SetResult(Events(sample.Timestamp, "late old reader"));
                await pending.Task;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Multiple(() =>
                {
                    Assert.That(first.IsVisible, Is.False);
                    Assert.That(first.EventReadPending, Is.False);
                    Assert.That(reopened.Recording().WindowsEvents, Is.SameAs(currentEvents));
                    Assert.That(reopened.EventMappings.Select(mapping => mapping.Event.Provider),
                        Is.EqualTo(new[] { "new reader" }));
                    Assert.That(_window.OwnedWindows.OfType<FlightRecorderWindow>().Single(), Is.SameAs(reopened));
                });
            }
            finally
            {
                pending.TrySetResult(IncidentEventResult.Unknown);
            }
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EventReaderFailuresLeaveTheOwnedRecorderUsableAndReportUnavailableCoverage(bool synchronous)
    {
        Record(0, 20);
        var failure = new InvalidOperationException("owned reader failure");
        _window.FlightRecorderEventReader = (_, _, _) =>
            synchronous ? throw failure : Task.FromException<IncidentEventResult>(failure);
        var recorder = Open();
        Assert.Multiple(() =>
        {
            Assert.That(recorder.IsVisible, Is.True);
            Assert.That(recorder.Owner, Is.SameAs(_window));
            Assert.That(recorder.EventReadPending, Is.False);
            Assert.That(recorder.SaveButton.IsEnabled, Is.True);
            Assert.That(recorder.RefreshButton.IsEnabled, Is.True);
            Assert.That(recorder.Recording().WindowsEvents.Events, Is.Empty);
            Assert.That(recorder.Recording().WindowsEvents.Coverage.Select(coverage => coverage.Status),
                Is.EqualTo(new[] { IncidentEventCoverageStatus.Unreadable, IncidentEventCoverageStatus.Unreadable }));
            Assert.That(Open(), Is.SameAs(recorder));
        });
    }

    private static void Run(Func<Task> action)
    {
        var previous = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var task = action();
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                _ = task.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false),
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }

            task.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
}
