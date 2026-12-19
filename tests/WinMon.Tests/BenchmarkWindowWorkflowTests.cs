using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.DiskSpeed;
using WinMon.MemorySpeedTest;
using WinMon.PerformanceTests;
using WinMon.Preferences;
using WinMon.Resources;
using WinMon.SpeedTest;
using System.IO;
using System.Net.Http;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
[SetCulture("en-US")]
[SetUICulture("en-US")]
public sealed class BenchmarkWindowWorkflowTests
{
    private SynchronizationContext? _previousContext;
    private List<string> _addedNavigationStyles = [];

    [SetUp]
    public void SetUp()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        _addedNavigationStyles = AddNavigationStyles(app);
        _previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_previousContext);
        foreach (var key in _addedNavigationStyles) Application.Current.Resources.Remove(key);
    }

    internal static List<string> AddNavigationStyles(Application app)
    {
        var added = new List<string>();
        Add("SettingsNavItem", typeof(ListBoxItem));
        Add("SettingsNavigation", typeof(ListBox));
        return added;

        void Add(string key, Type type)
        {
            if (app.Resources.Contains(key)) return;
            app.Resources[key] = new Style(type);
            added.Add(key);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NetworkProviderRequiresFreshConsentAndDisplaysItsProgress(bool cloudflare)
    {
        var completion = new TaskCompletionSource<SpeedTestResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var chosen = cloudflare ? SpeedTestProvider.Cloudflare : SpeedTestProvider.MLab;
        SpeedTestProvider? measured = null;
        var window = new SpeedTestView((provider, progress, token) =>
        {
            measured = provider;
            progress.Report(new(SpeedTestPhase.FindingServer, "Fixture Server"));
            progress.Report(new(SpeedTestPhase.Latency));
            progress.Report(new(SpeedTestPhase.Download, Point: new(1, 42, SpeedTestPhase.Download), Mbps: 42));
            progress.Report(new(SpeedTestPhase.Upload, Point: new(2, 12, SpeedTestPhase.Upload), Mbps: 12));
            return completion.Task.WaitAsync(token);
        });
        var host = new PerformanceTestsWindow(new MonitorPreferences(), PerformanceTestKind.Network, window);
        try
        {
            Assert.That(window.Footer.RunButton.IsEnabled, Is.False);
            Click(window.Footer.RunButton);
            Assert.That(measured, Is.Null);
            window.Consent.IsChecked = true;
            window.Provider.SelectedIndex = 1;
            Assert.That(window.Consent.IsChecked, Is.False);
            Assert.That(window.Chart.UseAdaptiveTimeAxis, Is.True);
            Assert.That(window.LatencyLabel.Text, Is.EqualTo(Strings.SpeedTestHttpLatency));
            window.Provider.SelectedIndex = cloudflare ? 1 : 0;
            Assert.That(window.Chart.UseAdaptiveTimeAxis, Is.EqualTo(cloudflare));
            window.Consent.IsChecked = true;
            Click(window.Footer.RunButton);
            PumpUntil(() => window.Footer.Status.Text == Strings.SpeedTestUploading);
            Assert.Multiple(() =>
            {
                Assert.That(measured, Is.EqualTo(chosen));
                Assert.That(window.ServerUsed.Text, Is.EqualTo("Fixture Server"));
                Assert.That(window.Chart.Points, Has.Count.EqualTo(2));
                Assert.That(window.ChartPlaceholder.Visibility, Is.EqualTo(Visibility.Collapsed));
                Assert.That(window.Provider.IsEnabled, Is.False);
                Assert.That(window.Consent.IsEnabled, Is.False);
            });
            completion.SetResult(new(45, 13, cloudflare ? null : 7.5, 8_000_000, cloudflare));
            PumpUntil(() => window.Footer.CopyButton.IsEnabled);
            Assert.That(window.Footer.Status.Text, Is.EqualTo(Strings.Format(
                cloudflare ? Strings.SpeedTestInterrupted : Strings.SpeedTestComplete, 8d)));
            Assert.That(window.LatencyValue.Text,
                Is.EqualTo(cloudflare ? Strings.Unavailable : Strings.Format(Strings.SpeedTestLatencyReading, "7.5")));
            Assert.That(window.Provider.IsEnabled, Is.True);
            Assert.That(window.Consent.IsEnabled, Is.True);
        }
        finally
        {
            host.Close();
        }
    }

    [Test]
    public void ShortcutRunShowsProgressAndMarksAResultFinishedOutOfSight()
    {
        var completion = new TaskCompletionSource<SpeedTestResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new SpeedTestView((_, _, token) => completion.Task.WaitAsync(token));
        var host = new PerformanceTestsWindow(new MonitorPreferences(), PerformanceTestKind.Network, window);
        try
        {
            var item = (ListBoxItem)host.Navigation.Items[(int)PerformanceTestKind.Network];
            window.Consent.IsChecked = true;
            host.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, new WindowlessInputSource(), 0, Key.F5)
                { RoutedEvent = Keyboard.KeyDownEvent });
            PumpUntil(() => window.Footer.RunLabel.Text == Strings.StressStop);
            Assert.Multiple(() =>
            {
                Assert.That(item.Tag, Is.EqualTo(PerformanceTestState.Running));
                Assert.That(AutomationProperties.GetItemStatus(item), Is.EqualTo(Strings.PerformanceTestsRunning));
                Assert.That(host.TaskbarItemInfo.ProgressState, Is.EqualTo(TaskbarItemProgressState.Indeterminate));
            });

            host.Navigation.SelectedIndex = (int)PerformanceTestKind.Memory;
            Assert.That(host.FooterContent.Content, Is.SameAs(window.Footer));
            completion.SetResult(new(45, 13, 7.5, 8_000_000));
            PumpUntil(() => item.Tag is PerformanceTestState.Finished);
            Assert.Multiple(() =>
            {
                Assert.That(AutomationProperties.GetItemStatus(item), Is.EqualTo(Strings.PerformanceTestsFinished));
                Assert.That(host.TaskbarItemInfo.ProgressState, Is.EqualTo(TaskbarItemProgressState.None));
                Assert.That(host.FooterContent.Content, Is.Not.SameAs(window.Footer));
            });

            host.Navigation.SelectedIndex = (int)PerformanceTestKind.Network;
            Assert.Multiple(() =>
            {
                Assert.That(item.Tag, Is.Null);
                Assert.That(AutomationProperties.GetItemStatus(item), Is.Empty);
                Assert.That(host.PageHeading.Text, Is.EqualTo(Strings.SpeedTestTitle));
            });
        }
        finally { host.Close(); }
    }

    [TestCase("unavailable")]
    [TestCase("transport-error")]
    [TestCase("cancelled")]
    public void NetworkFailureRestoresControlsWithoutPublishingAResult(string outcome)
    {
        var window = new SpeedTestView((_, progress, token) =>
        {
            progress.Report(new(SpeedTestPhase.Download));
            return outcome switch
            {
                "unavailable" => Task.FromException<SpeedTestResult>(new SpeedTestUnavailableException()),
                "transport-error" => Task.FromException<SpeedTestResult>(new HttpRequestException("Fixture failure")),
                _ => new TaskCompletionSource<SpeedTestResult>().Task.WaitAsync(token)
            };
        });
        var host = new PerformanceTestsWindow(new MonitorPreferences(), PerformanceTestKind.Network, window);
        try
        {
            window.Consent.IsChecked = true;
            Click(window.Footer.RunButton);
            if (outcome == "cancelled")
            {
                PumpUntil(() => window.Footer.Status.Text == Strings.SpeedTestDownloading);
                Click(window.Footer.RunButton);
            }

            PumpUntil(() => window.Provider.IsEnabled);
            var expected = outcome switch
            {
                "unavailable" => Strings.SpeedTestNoServer,
                "transport-error" => Strings.SpeedTestFailed,
                _ => Strings.StressStopped
            };
            Assert.That(window.Footer.Status.Text, Is.EqualTo(expected));
            Assert.That(window.Footer.CopyButton.IsEnabled, Is.False);
            Assert.That(window.Consent.IsEnabled, Is.True);
            Assert.That(window.Footer.RunButton.IsEnabled, Is.True);
        }
        finally
        {
            host.Close();
        }
    }

    [Test]
    [Category("Integration")]
    public void DiskWindowPresentsMedianRatesAndKeepsEachPassSelectable()
    {
        var systemDrive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        if (systemDrive.AvailableFreeSpace < 1024L * 1024 * 1024)
            Assert.Ignore("The default disk test selection needs 1 GiB of reported free space.");

        using var release = new ManualResetEventSlim();
        var passes = 0;
        var window = new DiskSpeedTestView((_, _, progress, token) =>
        {
            var pass = ++passes;
            progress.Report(new(DiskTestPhase.Write, new(1, 100 + pass)));
            progress.Report(new(DiskTestPhase.Read));
            progress.Report(new(DiskTestPhase.Read, new(1, 200 + pass)));
            if (pass == 1 && !release.Wait(TimeSpan.FromSeconds(5), token))
                throw new TimeoutException("The first pass did not receive its UI acknowledgement.");
            return new(200 + pass, 100 + pass);
        });
        var host = new PerformanceTestsWindow(new MonitorPreferences(), PerformanceTestKind.Disk, window);
        try
        {
            window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            PumpUntil(() => window.Footer.RunButton.IsEnabled);
            Assert.That(window.FreeSpace.Text, Is.Not.EqualTo("—"));
            Click(window.Footer.RunButton);
            PumpUntil(() =>
                window.Footer.Status.Text.Contains(Strings.DiskTestReading, StringComparison.CurrentCulture));
            Assert.That(window.Drives.IsEnabled, Is.False);
            Assert.That(window.Sizes.IsEnabled, Is.False);
            release.Set();
            PumpUntil(() => window.Footer.CopyButton.IsEnabled);
            Assert.Multiple(() =>
            {
                Assert.That(passes, Is.EqualTo(3));
                Assert.That(window.ReadValue.Text, Is.EqualTo(Strings.Format(Strings.DiskTestRate, 202d)));
                Assert.That(window.WriteValue.Text, Is.EqualTo(Strings.Format(Strings.DiskTestRate, 102d)));
                Assert.That(window.ChartPass.Items, Has.Count.EqualTo(4));
                Assert.That(window.PassLegend.Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(window.Drives.IsEnabled, Is.True);
            });
            window.ChartPass.SelectedIndex = 2;
            Assert.That(window.PassLegend.Visibility, Is.EqualTo(Visibility.Collapsed));
            window.ChartPass.SelectedIndex = 0;
            Assert.That(window.PassLegend.Visibility, Is.EqualTo(Visibility.Visible));
        }
        finally
        {
            release.Set();
            host.Close();
            if (!window.Drives.IsEnabled) PumpUntil(() => window.Drives.IsEnabled);
        }
    }

    [TestCase(0)]
    [TestCase(1)]
    [Category("Integration")]
    public void DiskStopKeepsOnlyCompletedPasses(int completed)
    {
        var systemDrive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        if (systemDrive.AvailableFreeSpace < 1024L * 1024 * 1024)
            Assert.Ignore("The default disk test selection needs 1 GiB of reported free space.");

        var partialPassStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var window = new DiskSpeedTestView((_, _, progress, token) =>
        {
            var pass = ++attempts;
            progress.Report(new(DiskTestPhase.Write, new(1, 100 + pass)));
            if (pass == completed + 1)
            {
                partialPassStarted.SetResult();
                if (!token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("The partial pass did not receive Stop.");
                token.ThrowIfCancellationRequested();
            }
            progress.Report(new(DiskTestPhase.Read, new(1, 200 + pass)));
            return new(200 + pass, 100 + pass);
        });
        Task run = Task.CompletedTask;
        try
        {
            window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            PumpUntil(() => window.Footer.RunButton.IsEnabled);
            run = window.RunOrStopAsync();
            PumpUntil(() => partialPassStarted.Task.IsCompleted);
            window.RunOrStopAsync().GetAwaiter().GetResult();
            PumpUntil(() => run.IsCompleted);
            run.GetAwaiter().GetResult();

            Assert.Multiple(() =>
            {
                Assert.That(attempts, Is.EqualTo(completed + 1));
                Assert.That(window.Footer.Status.Text, Is.EqualTo(
                    $"{Strings.StressStopped} · {Strings.Format(Strings.DiskTestPassesCompleted, completed, 3)}"));
                Assert.That(window.Chart.Passes, Has.Count.EqualTo(completed));
                Assert.That(window.Footer.CopyButton.IsEnabled, Is.EqualTo(completed > 0));
                Assert.That(window.Footer.RunButton.IsEnabled, Is.True);
            });
        }
        finally
        {
            window.ClosePage();
            if (!run.IsCompleted) PumpUntil(() => run.IsCompleted);
        }
    }

    [Test]
    [Category("Integration")]
    public void MemoryWindowDisplaysCompletedBandwidthAndLatency()
    {
        const ulong requiredBytes = 4UL * MemoryBenchmark.AllocationMiB * 1024 * 1024;
        if (WindowsHardwareProbe.AvailablePhysicalMemory() is not { } available || available < requiredBytes)
            Assert.Ignore("The memory benchmark needs its configured physical-memory headroom.");
        var window = new MemorySpeedTestView();
        var host = new PerformanceTestsWindow(new MonitorPreferences(), PerformanceTestKind.Memory, window);
        try
        {
            Click(window.Footer.RunButton);
            PumpUntil(() => window.Footer.RunLabel.Text == Strings.StressStart, TimeSpan.FromSeconds(45));
            Assert.That(window.Footer.Status.Text, Is.EqualTo(Strings.StressCompleted));
            Assert.That(window.Footer.CopyButton.IsEnabled, Is.True);
            Assert.That(window.Chart.Points, Has.Count.EqualTo(MemoryBenchmark.PassCount));
            Assert.That(window.ReadValue.Text, Is.Not.EqualTo("—"));
            Assert.That(window.WriteValue.Text, Is.Not.EqualTo("—"));
            Assert.That(window.CopyValue.Text, Is.Not.EqualTo("—"));
            Assert.That(window.LatencyValue.Text, Is.Not.EqualTo("—"));
        }
        finally
        {
            host.Close();
        }
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void PumpUntil(Func<bool> ready, TimeSpan? timeout = null)
    {
        if (ready()) return;
        var frame = new DispatcherFrame();
        var elapsed = Stopwatch.StartNew();
        var deadline = timeout ?? TimeSpan.FromSeconds(5);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5) };
        timer.Tick += (_, _) => frame.Continue = !ready() && elapsed.Elapsed < deadline;
        timer.Start();
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }

        Assert.That(ready(), Is.True, "The benchmark window did not publish its expected state.");
    }

    private sealed class WindowlessInputSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;

        protected override CompositionTarget GetCompositionTargetCore()
        {
            return null!;
        }
    }
}