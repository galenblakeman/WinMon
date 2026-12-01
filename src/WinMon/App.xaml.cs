using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using MonCore.Windows.Diagnostics;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.DiskSpeed;
using WinMon.MemorySpeedTest;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Shortcuts;
using WinMon.SpeedTest;
using WinMon.Stress;
using WinMon.Updates;

// ReSharper disable ConvertIfStatementToSwitchStatement

namespace WinMon;

/// <summary>Run a single local monitoring session or an isolated diagnostic smoke run.</summary>
public partial class App
{
    private Mutex? _instance;
    private bool _ownsInstance;
    private IDisposable? _activation;
    private DiagnosticLog? _log;
    private readonly Stopwatch _startupTime = Stopwatch.StartNew();

    /// <inheritdoc/>
    // WPF requires a void startup override; awaiting preferences preserves the UI synchronization context.
    // ReSharper disable once AsyncVoidEventHandlerMethod
    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args is [StressWorker.Argument, ..])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await Task.Run(() => StressWorker.Run(e.Args)));
            return;
        }

        _log = DiagnosticLog.StartApp();
        DispatcherUnhandledException += (_, failure) => _log?.Fatal(failure.Exception);
        Trace.TraceInformation("App.Start version={0} runtime={1} windows={2} store={3}",
            new Version(AppInfo.Version), Environment.Version, Environment.OSVersion.Version,
            !UpdatePolicy.GitHubUpdatesEnabled);
        if (e.Args is ["--service-action", var action, var service, var pidText, var createdText])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var result = 87;
            if (action is "start" or "stop" or "restart" &&
                int.TryParse(pidText, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) &&
                long.TryParse(createdText, NumberStyles.None, CultureInfo.InvariantCulture, out var created))
                try
                {
                    await Task.Run(() =>
                        WindowsServices.ExecuteAsync(service, action, pid, created, CancellationToken.None));
                    result = 0;
                }
                catch (Win32Exception ex)
                {
                    result = ex.NativeErrorCode;
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    result = 1237;
                }

            Shutdown(result);
            return;
        }

        if (e.Args is ["--apply-update", var directory, var token])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var code = await Task.Run(() => UpdateRuntime.RunHelper(directory, token));
            Shutdown(code);
            return;
        }

        // On Windows, the initial UI culture is the user's display language, independently of regional formats.
        // Keep newly created threads on that language too; ResourceManager supplies English when unavailable.
        AppLanguages.InitializeSystemDisplayCulture(CultureInfo.CurrentUICulture);
        AppLanguages.Apply(AppLanguages.SystemDefault);

        if (e.Args is
            [
                "--services-smoke-output" or "--usage-smoke-output" or "--capture-smoke-output" or
                "--connections-smoke-output",
                var servicesOutput
            ])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            var window = new MainWindow(true);
            MainWindow = window;
            window.Show();
            _ = RunServicesDiagnosticsAsync(window, Path.GetFullPath(servicesOutput), e.Args[0]);
            return;
        }

        if (e.Args is
            [
                "--smoke-output" or "--feature-smoke-output" or "--snapshot-smoke-output" or "--search-smoke-output"
                or "--compact-smoke-output" or "--examples-output" or "--chart-smoke-output"
                or "--gauges-smoke-output",
                _
            ])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            var window = new MainWindow(true, preferenceStore: new PreferenceStore(
                Path.Combine(Path.GetFullPath(e.Args[1]), "diagnostic-settings.json")));
            MainWindow = window;
            window.Show();
            _ = RunDiagnosticsAsync(window, Path.GetFullPath(e.Args[1]), e.Args[0] == "--feature-smoke-output",
                e.Args[0] == "--snapshot-smoke-output", e.Args[0] == "--search-smoke-output",
                e.Args[0] == "--compact-smoke-output", e.Args[0] == "--examples-output",
                e.Args[0] == "--chart-smoke-output", e.Args[0] == "--gauges-smoke-output");
            return;
        }

        if (e.Args is ["--profile-output", _, ..])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            var window = new MainWindow(true);
            MainWindow = window;
            window.Show();
            var seconds = e.Args.Length > 2 && int.TryParse(e.Args[2], out var requested)
                ? Math.Clamp(requested, 10, 3600)
                : 60;
            _ = RunProfileAsync(window, Path.GetFullPath(e.Args[1]), seconds);
            return;
        }

        if (e.Args is ["--stress-smoke-output", var stressOutput])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            var smokePreferences = new MonitorPreferences { Theme = "Dark" };
            ApplicationTheme.Apply(smokePreferences);
            var stress = new StressTestWindow(smokePreferences);
            MainWindow = stress;
            stress.Show();
            var output = Path.GetFullPath(stressOutput);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                await stress.RunSmokeAsync(output, timeout.Token);
                Shutdown();
            }
            catch (Exception ex)
            {
                Directory.CreateDirectory(output);
                await File.WriteAllTextAsync(Path.Combine(output, "failure.txt"), ex.ToString());
                Shutdown(1);
            }
            return;
        }

        if (e.Args is ["--network-speed-smoke-output" or "--memory-speed-smoke-output" or "--disk-speed-smoke-output", var speedOutput])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            var output = Path.GetFullPath(speedOutput);
            try
            {
                switch (e.Args[0])
                {
                    case "--memory-speed-smoke-output":
                        await MemorySpeedTestWindow.RunSmokeAsync(output);
                        break;
                    case "--disk-speed-smoke-output":
                        await DiskSpeedTestWindow.RunSmokeAsync(output);
                        break;
                    default:
                        await SpeedTestWindow.RunSmokeAsync(output);
                        break;
                }
                Shutdown();
            }
            catch (Exception ex)
            {
                Directory.CreateDirectory(output);
                await File.WriteAllTextAsync(Path.Combine(output, "failure.txt"), ex.ToString());
                Shutdown(1);
            }
            return;
        }

        // Read once before any localized windows are created.
        var preferenceStore = new PreferenceStore();
        var preferences = await preferenceStore.LoadAsync();
        Trace.TraceInformation("Startup.PreferencesLoaded elapsedMs={0}", _startupTime.ElapsedMilliseconds);
        AppLanguages.Apply(preferences.Language);
        if (e.Args is ["--stress-test"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _instance = new Mutex(true, @"Local\WinMon.StressTest", out _ownsInstance);
            if (!_ownsInstance)
            {
                await Task.Run(() => InstanceActivation.SignalRunningInstance(StressTestWindow.ActivationEvent));
                Shutdown();
                return;
            }

            base.OnStartup(e);
            ApplicationTheme.Apply(preferences);
            var stress = new StressTestWindow(preferences);
            MainWindow = stress;
            _activation = InstanceActivation.Listen(() => stress.Dispatcher.BeginInvoke(stress.Restore),
                StressTestWindow.ActivationEvent);
            stress.Closed += (_, _) => Shutdown();
            stress.Show();
            return;
        }

        if (e.Args is [SpeedTestWindow.Argument or MemorySpeedTestWindow.Argument])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var memory = e.Args[0] == MemorySpeedTestWindow.Argument;
            var mutex = memory ? MemorySpeedTestWindow.InstanceMutex : SpeedTestWindow.InstanceMutex;
            var activation = memory ? MemorySpeedTestWindow.ActivationEvent : SpeedTestWindow.ActivationEvent;
            _instance = new Mutex(true, mutex, out _ownsInstance);
            if (!_ownsInstance)
            {
                await Task.Run(() => InstanceActivation.SignalRunningInstance(activation));
                Shutdown();
                return;
            }

            base.OnStartup(e);
            ApplicationTheme.Apply(preferences);
            Window speedTest;
            Action restore;
            if (memory)
            {
                var window = new MemorySpeedTestWindow(preferences);
                speedTest = window;
                restore = window.Restore;
            }
            else
            {
                var window = new SpeedTestWindow(preferences);
                speedTest = window;
                restore = window.Restore;
            }
            MainWindow = speedTest;
            _activation = InstanceActivation.Listen(() => Dispatcher.BeginInvoke(restore), activation);
            speedTest.Closed += (_, _) => Shutdown();
            speedTest.Show();
            return;
        }

        if (e.Args is [DiskSpeedTestWindow.Argument])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _instance = new Mutex(true, DiskSpeedTestWindow.InstanceMutex, out _ownsInstance);
            if (!_ownsInstance)
            {
                await Task.Run(() => InstanceActivation.SignalRunningInstance(DiskSpeedTestWindow.ActivationEvent));
                Shutdown();
                return;
            }

            base.OnStartup(e);
            ApplicationTheme.Apply(preferences);
            var diskSpeedTest = new DiskSpeedTestWindow(preferences);
            MainWindow = diskSpeedTest;
            _activation = InstanceActivation.Listen(() => diskSpeedTest.Dispatcher.BeginInvoke(diskSpeedTest.Restore),
                DiskSpeedTestWindow.ActivationEvent);
            diskSpeedTest.Closed += (_, _) => Shutdown();
            diskSpeedTest.Show();
            return;
        }

        UpdateRuntime.AcceptResultArguments(e.Args);
        if (UpdateRuntime.IsUpdating() && !UpdateRuntime.IsExpectedRestart)
        {
            Trace.TraceInformation("Startup.UpdateInProgress");
            Shutdown(e.Args is ["--install-network-service" or "--install-sensor-service"] ? 1618 : 0);
            return;
        }

        _instance = new Mutex(true, @"Local\WinMon.CpuMonitor", out _ownsInstance);
        if (!_ownsInstance)
        {
            Trace.TraceInformation("Startup.AlreadyRunning");
            if (e.Args is ["--install-network-service" or "--install-sensor-service"])
            {
                Shutdown(1618);
                return;
            }

            if (!InstanceActivation.SignalRunningInstance())
                MessageDialog.ShowNotice(null, Strings.WinMonIsAlreadyRunningRestoreItFromTheNotificationArea,
                    Strings.WinMon);
            Shutdown();
            return;
        }

        if (e.Args is ["--install-network-service"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var result = 1;
            try
            {
                await using var controller = new NetworkMonitoringController();
                result = await InstallNetworkServiceAsync(controller, preferenceStore);
            }
            catch (Exception exception)
            {
                Trace.TraceError("Network.InstallerSetupFailed: {0}", exception);
            }

            Shutdown(result);
            return;
        }

        if (e.Args is ["--install-sensor-service"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var result = 1;
            try
            {
                await using var client = new CpuTemperatureClient();
                result = await InstallSensorServiceAsync(client, preferenceStore);
            }
            catch (Exception exception)
            {
                Trace.TraceError("Sensor.InstallerSetupFailed: {0}", exception);
            }

            Shutdown(result);
            return;
        }

        _activation =
            InstanceActivation.Listen(() => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.ShowRequested()));
        // Load the PDH provider alongside window startup so the first capture can use the warmed provider.
        new Thread(WindowsFrameSource.WarmUpMemoryCounters)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal
        }.Start();
        base.OnStartup(e);
        MainWindow = new MainWindow(false, preferences, preferenceStore);
        MainWindow.Show();
        Trace.TraceInformation("Startup.WindowShown elapsedMs={0}", _startupTime.ElapsedMilliseconds);
    }

    internal static async Task<int> InstallNetworkServiceAsync(NetworkMonitoringController controller,
        PreferenceStore preferenceStore)
    {
        var result = await controller.ChangeAsync(true, CancellationToken.None);
        if (!result.Success) return 1;
        var preferences = await preferenceStore.LoadAsync();
        await preferenceStore.SaveAsync(preferences with { ProcessNetworkMonitoringEnabled = true });
        return 0;
    }

    internal static async Task<int> InstallSensorServiceAsync(CpuTemperatureClient client,
        PreferenceStore preferenceStore)
    {
        var result = await client.ChangeAsync(true, CancellationToken.None);
        if (!result.Success) return 1;
        var preferences = await preferenceStore.LoadAsync();
        await preferenceStore.SaveAsync(preferences with { CpuTemperatureMonitoringEnabled = true });
        return 0;
    }

    private async Task RunDiagnosticsAsync(MainWindow window, string output, bool featuresOnly,
        bool snapshotsOnly = false, bool searchOnly = false, bool compactOnly = false, bool examplesOnly = false,
        bool chartsOnly = false, bool gaugesOnly = false)
    {
        var exitCode = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            if (gaugesOnly)
            {
                Directory.CreateDirectory(output);
                await WindowDiagnostics.CaptureGaugeDiagnosticsAsync(output, timeout.Token);
            }
            else if (chartsOnly)
            {
                Directory.CreateDirectory(output);
                await Task.Delay(TimeSpan.FromSeconds(8), timeout.Token);
                await new WindowDiagnostics(window).CaptureChartDiagnosticsAsync(output, timeout.Token);
            }
            else if (examplesOnly)
            {
                Directory.CreateDirectory(output);
                await WindowDiagnostics.CaptureExamplesAsync(output, timeout.Token);
            }
            else if (compactOnly)
            {
                Directory.CreateDirectory(output);
                await Task.Delay(TimeSpan.FromSeconds(4), timeout.Token);
                await new WindowDiagnostics(window).CaptureCompactDiagnosticsAsync(output, timeout.Token);
            }
            else if (searchOnly)
            {
                Directory.CreateDirectory(output);
                await Task.Delay(TimeSpan.FromSeconds(8), timeout.Token);
                await new WindowDiagnostics(window).CaptureSearchDiagnosticsAsync(output, timeout.Token);
            }
            else if (snapshotsOnly)
            {
                Directory.CreateDirectory(output);
                await WindowDiagnostics.CaptureDesignFixtureAsync(output, timeout.Token);
                await WindowDiagnostics.CapturePinsFixtureAsync(output, timeout.Token);
            }
            else if (featuresOnly)
            {
                await new WindowDiagnostics(window).CaptureFeatureDiagnosticsAsync(output, timeout.Token);
            }
            else
            {
                await new WindowDiagnostics(window).CaptureDiagnosticAsync(output, timeout.Token);
            }
        }
        catch (Exception ex)
        {
            exitCode = 1;
            Trace.TraceError("WinMon diagnostic validation failed: {0}", ex);
            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(output, "failure.txt"), ex.ToString(), CancellationToken.None);
        }
        finally
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task;
            Shutdown(exitCode);
        }
    }

    private async Task RunProfileAsync(MainWindow window, string output, int seconds)
    {
        var exitCode = 0;
        try
        {
            await new WindowDiagnostics(window).CaptureProfileAsync(output, seconds, CancellationToken.None);
        }
        catch (Exception ex)
        {
            exitCode = 1;
            Trace.TraceError("WinMon profile failed: {0}", ex);
            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(output, "failure.txt"), ex.ToString(), CancellationToken.None);
        }
        finally
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task;
            Shutdown(exitCode);
        }
    }

    /// <inheritdoc/>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (!e.Cancel) (MainWindow as MainWindow)?.SaveForSessionEnd();
    }

    /// <inheritdoc/>
    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _activation?.Dispose();
            UpdateLauncher.Dispose();
            if (_ownsInstance) _instance?.ReleaseMutex();
            _instance?.Dispose();
            base.OnExit(e);
            Trace.TraceInformation("App.Exit code={0}", e.ApplicationExitCode);
        }
        finally
        {
            _log?.Dispose();
        }
    }

    private async Task RunServicesDiagnosticsAsync(MainWindow window, string output, string mode)
    {
        var exit = 0;
        // The Settings gallery may spend a second per render retrying native-caption activation before its
        // content fallback. Its growing desktop gallery needs more than the ordinary service smoke budget.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(mode == "--capture-smoke-output" ? 90 : 60));
        try
        {
            Directory.CreateDirectory(output);
            var diagnostics = new WindowDiagnostics(window);
            await Task.Delay(mode == "--services-smoke-output" ? 5000 : 1000, timeout.Token);
            await (mode switch
            {
                "--usage-smoke-output" => WindowDiagnostics.CaptureUsageDiagnosticsAsync(output, timeout.Token),
                "--connections-smoke-output" => WindowDiagnostics.CaptureConnectionsDiagnosticsAsync(output,
                    timeout.Token),
                "--capture-smoke-output" => WindowDiagnostics.CaptureAutoCaptureDiagnosticsAsync(output, timeout.Token),
                _ => diagnostics.CaptureServicesDiagnosticsAsync(output, timeout.Token)
            });
        }
        catch (Exception ex)
        {
            exit = 1;
            Directory.CreateDirectory(output);
            // Record the failure even when it was the timeout.
            await File.WriteAllTextAsync(Path.Combine(output, "failure.txt"), ex.ToString(), CancellationToken.None);
        }
        finally
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task;
            Shutdown(exit);
        }
    }
}
