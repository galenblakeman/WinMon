using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.MemorySpeedTest;
using WinMon.Preferences;
using WinMon.Resources;
using WinMon.Stress;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
[SetCulture("en-US")]
[SetUICulture("en-US")]
public sealed class ToolWindowStateCharacterizationTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

    private delegate bool ReadLimit(TextBox input, bool applies, double? temperature, out double? limit);

    private delegate void Readings(double? cpu, double? gpu, double? cpuTemperature, double? gpuTemperature,
        double? workerGpu, IReadOnlyList<double?>? processors, double? cpuTemperatureForDisplay, long timestamp);

    private bool _addedSegment;

    [SetUp]
    public void AddResources()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (!app.Resources.Contains("ChartModeSegment"))
        {
            app.Resources["ChartModeSegment"] = new Style(typeof(RadioButton));
            _addedSegment = true;
        }
    }

    [TearDown]
    public void RemoveResources()
    {
        if (_addedSegment) Application.Current.Resources.Remove("ChartModeSegment");
        _addedSegment = false;
    }

    [Test]
    public void MemoryLatencyChainVisitsOneSlotPerCacheLineAndHonorsCancellation()
    {
        var build = typeof(MemoryBenchmark).GetMethod("BuildAccessChain", Static)!
            .CreateDelegate<Action<int[], CancellationToken>>();
        const int stride = 16;
        const int count = 64;
        var buffer = Enumerable.Repeat(-1, count * stride).ToArray();
        build(buffer, CancellationToken.None);
        var visited = new HashSet<int>();
        var node = 0;
        do
        {
            Assert.That(node, Is.InRange(0, buffer.Length - stride));
            Assert.That(node % stride, Is.Zero);
            Assert.That(visited.Add(node), Is.True);
            node = buffer[node];
        } while (node != 0);

        Assert.That(visited, Has.Count.EqualTo(count));
        Assert.That(buffer.Where((_, index) => index % stride != 0), Is.All.EqualTo(-1));
        Assert.That(() => build(buffer, new CancellationToken(true)), Throws.TypeOf<OperationCanceledException>());
    }

    [Test]
    public void MemoryRunButtonCanStopAnActiveRunAndReturnsToStart()
    {
        var window = new MemorySpeedTestView();
        try
        {
            var setRunning = typeof(MemorySpeedTestView).GetMethod("SetRunning", Instance)!
                .CreateDelegate<Action<bool>>(window);
            Assert.That(window.Footer.RunLabel.Text, Is.EqualTo(Strings.StressStart));
            setRunning(true);
            Assert.That(window.Footer.RunLabel.Text, Is.EqualTo(Strings.StressStop));
            Assert.That(window.Footer.RunButton.IsEnabled, Is.True);
            setRunning(false);
            Assert.That(window.Footer.RunLabel.Text, Is.EqualTo(Strings.StressStart));
        }
        finally
        {
            window.ClosePage();
        }
    }

    [Test]
    public void StressWorkloadValidationKeepsWorkerAndDurationBoundaries()
    {
        Assert.Multiple(() =>
        {
            Assert.That(StressWorker.ValidSettings(1, 1, null), Is.True);
            Assert.That(StressWorker.ValidSettings(Environment.ProcessorCount, StressWorker.MaximumSeconds, null),
                Is.True);
            Assert.That(StressWorker.ValidSettings(0, 1, "fixture-adapter"), Is.True);
            Assert.That(StressWorker.ValidSettings(0, 1, null), Is.False);
            Assert.That(StressWorker.ValidSettings(-1, 1, "fixture-adapter"), Is.False);
            Assert.That(StressWorker.ValidSettings(Environment.ProcessorCount + 1, 1, null), Is.False);
            Assert.That(StressWorker.ValidSettings(1, 0, null), Is.False);
            Assert.That(StressWorker.ValidSettings(1, StressWorker.MaximumSeconds + 1, null), Is.False);
        });
    }

    [Test]
    public void StressOutcomeTextDistinguishesSafetyAndGpuFailures()
    {
        var format = typeof(StressTestView).GetMethod("OutcomeText", Static)!
            .CreateDelegate<Func<StressOutcome, string>>();
        var cases = new (StressOutcome Outcome, string Text)[]
        {
            (StressOutcome.Completed, Strings.StressCompleted), (StressOutcome.Stopped, Strings.StressStopped),
            (StressOutcome.TemperatureLimit, Strings.StressLimitReached),
            (StressOutcome.SensorLost, Strings.StressSensorLost),
            (StressOutcome.GpuUnavailable, Strings.StressGpuUnavailable),
            (StressOutcome.GpuDeviceLost, Strings.StressGpuLost),
            (StressOutcome.Failed, Strings.StressFailed)
        };
        foreach (var (outcome, text) in cases) Assert.That(format(outcome), Is.EqualTo(text), outcome.ToString());
    }

    [Test]
    public void StressLimitsReflectFreshnessAndKeepAnEnteredLimitEditable()
    {
        var window = new StressTestView(new MonitorPreferences());
        try
        {
            window.CpuMode.IsChecked = true;
            var parse = typeof(StressTestView).GetMethod("TryLimit", Instance)!.CreateDelegate<ReadLimit>(window);
            Assert.That(parse(window.CpuLimit, true, null, out var limit), Is.True);
            Assert.That(limit, Is.Null);
            window.CpuLimit.Text = "75";
            Assert.That(parse(window.CpuLimit, true, 60, out _), Is.False);
            Assert.That(window.Footer.Status.Text, Is.EqualTo(Strings.StressSensorRequired));
            var show = typeof(StressTestView).GetMethod("UpdateReadings", Instance)!.CreateDelegate<Readings>(window);
            show(31, null, 60, null, null, [31, null], null, Stopwatch.GetTimestamp());
            Assert.That(window.CpuLimit.IsEnabled, Is.True);
            Assert.That(window.CpuUsage.Text, Is.EqualTo(0.31.ToString("P0")));
            Assert.That(window.ProcessorPreview.ItemsSource, Is.Not.Null);
            var preview = window.ProcessorPreview.ItemsSource;
            show(31, null, 60, null, null, [31, null], null, Stopwatch.GetTimestamp());
            Assert.That(window.ProcessorPreview.ItemsSource, Is.SameAs(preview));
            Assert.That(parse(window.CpuLimit, true, 60, out limit), Is.True);
            Assert.That(limit, Is.EqualTo(75));
            Assert.That(parse(window.CpuLimit, true, 75, out _), Is.False);
            Assert.That(window.Footer.Status.Text, Is.EqualTo(Strings.StressLimitReached));
            window.CpuLimit.Text = "bad";
            Assert.That(parse(window.CpuLimit, true, 60, out _), Is.False);
            Assert.That(window.Footer.Status.Text, Is.EqualTo(Strings.StressInvalidLimit));
            show(null, null, null, null, null, null, null, 0);
            Assert.That(window.CpuLimit.IsEnabled, Is.True);
            Assert.That(window.GpuLimit.IsEnabled, Is.False);
        }
        finally
        {
            window.ClosePage();
        }
    }

    [Test]
    public void StressResultsReflectSampledPeaksAndCompletedThroughput()
    {
        using var run = new CancellationTokenSource();
        var window = new StressTestView(new MonitorPreferences());
        try
        {
            var type = typeof(StressTestView);
            window.Adapters.ItemsSource = new[]
                { new WindowsGpuDevice("fixture-id", "Fixture GPU", "fixture-adapter") };
            window.Adapters.SelectedIndex = 0;
            window.BothMode.IsChecked = true;
            type.GetField("_run", Instance)!.SetValue(window, run);
            type.GetField("_duration", Instance)!.SetValue(window, 60);
            var elapsed = (Stopwatch)type.GetField("_elapsed", Instance)!.GetValue(window)!;
            elapsed.Start();
            var show = type.GetMethod("UpdateReadings", Instance)!.CreateDelegate<Readings>(window);
            var tick = type.GetMethod("OnWatchdog", Instance)!.CreateDelegate<EventHandler>(window);
            tick(window, EventArgs.Empty);
            Assert.That(window.Footer.Status.Text, Does.Contain("00:"));
            show(84, 68, 61, 66, 51, null, 63, Stopwatch.GetTimestamp());
            show(42, 20, 50, 56, 24, null, null, Stopwatch.GetTimestamp());
            Assert.That(window.Chart.Points, Has.Count.EqualTo(2));
            Assert.That(window.CpuUsage.Text, Is.EqualTo(0.42.ToString("P0")));
            type.GetField("_outcome", Instance)!.SetValue(window, StressOutcome.Completed);
            type.GetField("_resultWork", Instance)!.SetValue(window,
                new StressWork(TimeSpan.TicksPerMinute, 2_000_000, 3_000_000_000));
            type.GetMethod("ShowThroughput", Instance)!.CreateDelegate<Action>(window)();
            type.GetMethod("RefreshReadouts", Instance)!.CreateDelegate<Action>(window)();
            var result = type.GetMethod("FormatResult", Instance)!.CreateDelegate<Func<string>>(window)();
            Assert.Multiple(() =>
            {
                Assert.That(window.CpuUsage.Text, Is.EqualTo(0.84.ToString("P0")));
                Assert.That(window.GpuUsage.Text, Is.EqualTo(0.68.ToString("P0")));
                Assert.That(window.ThroughputHeader.Text,
                    Is.EqualTo(Strings.Format(Strings.StressThroughput, StressWork.Version)));
                Assert.That(result, Does.Contain($"{Strings.GPU}\tFixture GPU"));
                Assert.That(result, Does.Contain(window.CpuThroughput.Text));
                Assert.That(result, Does.Contain(window.GpuThroughput.Text));
            });
        }
        finally
        {
            window.ClosePage();
        }
    }

    [Test]
    public void StressRunPublishesTheCompletedScoreAndRestoresControls()
    {
        var window = new StressTestView(new MonitorPreferences());
        var priorContext = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
            window.CpuMode.IsChecked = true;
            var starting = window.RunOrStopAsync((workers, seconds, adapter, ready, _, record, _) =>
            {
                Assert.That(workers, Is.EqualTo(Environment.ProcessorCount));
                Assert.That(seconds, Is.EqualTo(60));
                Assert.That(adapter, Is.Null);
                ready(42);
                record(new StressWork(TimeSpan.TicksPerMinute, 2_000_000, 0));
                return Task.FromResult(StressOutcome.Completed);
            });
            PumpStressDispatcher(starting);
            Assert.That(window.Settings.IsEnabled, Is.True);
            Assert.That(window.Footer.CopyButton.IsEnabled, Is.True);
            Assert.That(window.ThroughputHeader.Text,
                Is.EqualTo(Strings.Format(Strings.StressThroughput, StressWork.Version)));
            Assert.That(window.Footer.Status.Text, Does.Contain(Strings.StressCompleted));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(priorContext);
            window.ClosePage();
        }
    }

    [Test]
    public void StressLoadPublishesAdapterAvailabilityAndCancelsOnClose()
    {
        var window = new StressTestView(new MonitorPreferences());
        var priorContext = SynchronizationContext.Current;
        var closed = false;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
            window.CpuMode.IsChecked = true;
            var lifetime =
                (CancellationTokenSource)typeof(StressTestView).GetField("_lifetime", Instance)!.GetValue(window)!;
            window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            PumpStressDispatcher(WaitForAsync(() =>
                window.Adapters.ItemsSource is not null && window.ProcessorPreview.ItemsSource is not null));
            Assert.That(window.GpuMode.IsEnabled, Is.EqualTo(window.Adapters.Items.Count > 0));
            window.ClosePage();
            closed = true;
            Assert.That(lifetime.IsCancellationRequested, Is.True);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(priorContext);
            if (!closed) window.ClosePage();
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }

    private static void PumpStressDispatcher(Task work)
    {
        if (!work.IsCompleted)
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            work = work.WaitAsync(TimeSpan.FromSeconds(10));
            _ = work.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }

        work.GetAwaiter().GetResult();
    }

    [Test]
    public void AutomaticIncidentSaveClassifiesExpectedStorageFailuresOnly()
    {
        var handled = typeof(MainWindow).GetMethod("IsIncidentWriteError", Static)!
            .CreateDelegate<Func<Exception, bool>>();
        Exception[] expected =
        [
            new IOException(), new UnauthorizedAccessException(), new ArgumentException(),
            new NotSupportedException(), new JsonException(), new InvalidDataException()
        ];
        Assert.That(expected.Select(handled), Is.All.True);
        Assert.That(handled(new InvalidOperationException()), Is.False);
        Assert.That(handled(new OperationCanceledException()), Is.False);
    }
}