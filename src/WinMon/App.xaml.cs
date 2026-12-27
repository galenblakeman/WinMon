using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using MonCore.Windows.Diagnostics;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Monitoring;
using WinMon.PerformanceTests;
using WinMon.Preferences;
using WinMon.Shortcuts;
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

    internal bool HasDiagnosticLogForFixture => _log is not null;
    internal bool OwnsInstanceForFixture => _ownsInstance;
    internal bool HasActivationForFixture => _activation is not null;

    /// <inheritdoc/>
    // WPF requires a void startup override; awaiting preferences preserves the UI synchronization context.
    // ReSharper disable once AsyncVoidEventHandlerMethod
    protected override async void OnStartup(StartupEventArgs e)
    {
        var mode = GetStartupMode(e.Args);
        if (mode == StartupMode.StressWorker)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await Task.Run(() => StressWorker.Run(e.Args)));
            return;
        }

        StartLogging();
        if (mode is StartupMode.ServiceAction or StartupMode.ApplyUpdate)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await RunCommandAsync(mode, e.Args));
            return;
        }

        // On Windows, the initial UI culture is the user's display language, independently of regional formats.
        // Keep newly created threads on that language too; ResourceManager supplies English when unavailable.
        AppLanguages.InitializeSystemDisplayCulture(CultureInfo.CurrentUICulture);
        AppLanguages.Apply(AppLanguages.SystemDefault);
        if (IsDiagnosticMode(mode))
        {
            await StartDiagnosticAsync(e, mode);
            return;
        }

        // Read once before any localized windows are created.
        var preferenceStore = new PreferenceStore();
        var preferences = await preferenceStore.LoadAsync();
        Trace.TraceInformation("Startup.PreferencesLoaded elapsedMs={0}", _startupTime.ElapsedMilliseconds);
        AppLanguages.Apply(preferences.Language);
        if (TryGetTool(mode, out var mutex, out var activation))
        {
            await StartStandaloneToolAsync(e, mode, preferences, mutex, activation);
            return;
        }

        await StartMonitorAsync(e, mode, preferences, preferenceStore);
    }

    private void StartLogging()
    {
        _log = DiagnosticLog.StartApp();
        DispatcherUnhandledException += (_, failure) => _log?.Fatal(failure.Exception);
        Trace.TraceInformation("App.Start version={0} runtime={1} windows={2} store={3}",
            new Version(AppInfo.Version), Environment.Version, Environment.OSVersion.Version,
            !UpdatePolicy.GitHubUpdatesEnabled);
    }

    private static Task<int> RunCommandAsync(StartupMode mode, string[] args)
    {
        return mode == StartupMode.ServiceAction
            ? RunServiceActionAsync(args[1], args[2], args[3], args[4])
            : Task.Run(() => UpdateRuntime.RunHelper(args[1], args[2]));
    }

    internal static Task<int> RunServiceActionAsync(string action, string service, string pidText, string createdText,
        Func<string, string, int, long, Task>? execute = null)
    {
        if (action is not ("start" or "stop" or "restart") ||
            !int.TryParse(pidText, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
            !long.TryParse(createdText, NumberStyles.None, CultureInfo.InvariantCulture, out var created))
            return Task.FromResult(87);

        return ExecuteServiceActionAsync(() => execute is null
            ? WindowsServices.ExecuteAsync(service, action, pid, created, CancellationToken.None)
            : execute(service, action, pid, created));
    }

    private static async Task<int> ExecuteServiceActionAsync(Func<Task> execute)
    {
        try
        {
            await Task.Run(execute);
            return 0;
        }
        catch (Win32Exception ex)
        {
            return ex.NativeErrorCode;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return 1237;
        }
    }

    internal static bool TryGetTool(StartupMode mode, out string mutex, out string activation)
    {
        if (mode is StartupMode.PerformanceTests or StartupMode.Stress or StartupMode.NetworkSpeed
            or StartupMode.MemorySpeed or StartupMode.DiskSpeed)
        {
            mutex = PerformanceTestsWindow.InstanceMutex;
            activation = PerformanceTestsWindow.ActivationEvent(InitialPerformanceTest(mode));
            return true;
        }

        mutex = activation = "";
        return false;
    }

    private static PerformanceTestKind? InitialPerformanceTest(StartupMode mode)
    {
        return mode switch
        {
            StartupMode.Stress => PerformanceTestKind.Stress,
            StartupMode.MemorySpeed => PerformanceTestKind.Memory,
            StartupMode.DiskSpeed => PerformanceTestKind.Disk,
            StartupMode.NetworkSpeed => PerformanceTestKind.Network,
            _ => null
        };
    }

    private async Task StartStandaloneToolAsync(StartupEventArgs e, StartupMode mode, MonitorPreferences preferences,
        string mutex, string activation)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _instance = new Mutex(true, mutex, out _ownsInstance);
        if (!_ownsInstance)
        {
            await Task.Run(() => InstanceActivation.SignalRunningInstance(activation));
            Shutdown();
            return;
        }

        base.OnStartup(e);
        ApplicationTheme.Apply(preferences);
        var window = CreateToolWindow(mode, preferences);
        MainWindow = window;

        var listeners = new List<IDisposable> { Listen(null) };
        foreach (var kind in Enum.GetValues<PerformanceTestKind>()) listeners.Add(Listen(kind));
        window.Closed += (_, _) =>
        {
            foreach (var listener in listeners) listener.Dispose();
            Shutdown();
        };
        window.Show();

        IDisposable Listen(PerformanceTestKind? kind)
        {
            return InstanceActivation.Listen(
                () => window.Dispatcher.BeginInvoke(() => window.Restore(kind)),
                PerformanceTestsWindow.ActivationEvent(kind));
        }
    }

    internal static PerformanceTestsWindow CreateToolWindow(StartupMode mode, MonitorPreferences preferences)
    {
        return new PerformanceTestsWindow(preferences, InitialPerformanceTest(mode) ?? PerformanceTestKind.Stress);
    }

    private async Task StartMonitorAsync(StartupEventArgs e, StartupMode mode, MonitorPreferences preferences,
        PreferenceStore preferenceStore)
    {
        if (!ClaimMonitor(e.Args, mode)) return;
        if (IsInstaller(mode)) await StartSetupAsync(mode, preferenceStore);
        else OpenMonitor(e, preferences, preferenceStore);
    }

    private async Task StartSetupAsync(StartupMode mode, PreferenceStore preferenceStore)
    {
        switch (mode)
        {
            case StartupMode.InstallNetwork:
                await StartInstallerAsync("Network", async () =>
                {
                    await using var controller = new NetworkMonitoringController();
                    return await InstallNetworkServiceAsync(controller, preferenceStore);
                });
                break;
            case StartupMode.InstallSensors:
                await StartInstallerAsync("Sensor", async () =>
                {
                    await using var client = new CpuTemperatureClient();
                    return await InstallSensorServiceAsync(client, preferenceStore);
                });
                break;
            case StartupMode.InstallCollection:
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Shutdown(await InstallCollectionServiceAsync(NetworkSetupBroker.CollectionAvailable,
                    BackgroundCollectionController.ApplyAsync));
                break;
            case StartupMode.UninstallServices:
            case StartupMode.UninstallServicesAndHistory:
                await StartServiceUninstallerAsync(mode == StartupMode.UninstallServicesAndHistory);
                break;
        }
    }

    private bool ClaimMonitor(string[] args, StartupMode mode)
    {
        UpdateRuntime.AcceptResultArguments(args);
        if (RejectForActiveUpdate(mode)) return false;

        _instance = new Mutex(true, @"Local\WinMon.CpuMonitor", out _ownsInstance);
        if (_ownsInstance) return true;
        SignalExistingMonitor(mode);
        return false;
    }

    private bool RejectForActiveUpdate(StartupMode mode)
    {
        if (!UpdateRuntime.IsUpdating() || UpdateRuntime.IsExpectedRestart) return false;
        Trace.TraceInformation("Startup.UpdateInProgress");
        Shutdown(BusyMonitorExitCode(mode));
        return true;
    }

    private void SignalExistingMonitor(StartupMode mode)
    {
        Trace.TraceInformation("Startup.AlreadyRunning");
        if (IsInstaller(mode))
        {
            Shutdown(1618);
            return;
        }

        if (!InstanceActivation.SignalRunningInstance())
            MessageDialog.ShowNotice(null, Strings.WinMonIsAlreadyRunningRestoreItFromTheNotificationArea,
                Strings.WinMon);
        Shutdown();
    }

    internal static int BusyMonitorExitCode(StartupMode mode)
    {
        return IsInstaller(mode) ? 1618 : 0;
    }

    private static bool IsInstaller(StartupMode mode)
    {
        return mode is StartupMode.InstallNetwork or StartupMode.InstallSensors or StartupMode.InstallCollection or
            StartupMode.UninstallServices or StartupMode.UninstallServicesAndHistory;
    }

    private async Task StartServiceUninstallerAsync(bool deleteHistory)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var result = 7;
        try
        {
            if (NetworkSetupBroker.Supported)
                result = await ServiceUninstallController.RunAsync(deleteHistory);
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Uninstall.ServiceCleanupFailed: {0}", error);
        }
        Shutdown(result);
    }

    private async Task StartInstallerAsync(string service, Func<Task<int>> install)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var result = 1;
        try
        {
            result = await install();
        }
        catch (Exception exception)
        {
            Trace.TraceError(service + ".InstallerSetupFailed: {0}", exception);
        }

        Shutdown(result);
    }

    private void OpenMonitor(StartupEventArgs e, MonitorPreferences preferences, PreferenceStore preferenceStore)
    {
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

    internal static Task<int> InstallNetworkServiceAsync(NetworkMonitoringController controller,
        PreferenceStore preferenceStore)
    {
        return InstallServiceAsync(async () => (await controller.ChangeAsync(true, CancellationToken.None)).Success,
            preferenceStore, preferences => preferences with { ProcessNetworkMonitoringEnabled = true });
    }

    internal static Task<int> InstallSensorServiceAsync(CpuTemperatureClient client, PreferenceStore preferenceStore)
    {
        return InstallServiceAsync(async () => (await client.ChangeAsync(true, CancellationToken.None)).Success,
            preferenceStore, preferences => preferences with { CpuTemperatureMonitoringEnabled = true });
    }

    private static async Task<int> InstallServiceAsync(Func<Task<bool>> install, PreferenceStore preferenceStore,
        Func<MonitorPreferences, MonitorPreferences> enable)
    {
        if (!await install()) return 1;
        await preferenceStore.SaveAsync(enable(await preferenceStore.LoadAsync()));
        return 0;
    }

    internal async Task RunDiagnosticsAsync(MainWindow window, string output, string mode)
    {
        var exitCode = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            if (mode is not ("--feature-smoke-output" or "--smoke-output")) Directory.CreateDirectory(output);
            switch (mode)
            {
                case "--pop-out-smoke-output":
                    await new WindowDiagnostics(window).CapturePopOutMonitorsAsync(output, timeout.Token);
                    break;
                case "--gauges-smoke-output":
                    await WindowDiagnostics.CaptureGaugeDiagnosticsAsync(output, timeout.Token);
                    break;
                case "--chart-smoke-output":
                    await Task.Delay(TimeSpan.FromSeconds(8), timeout.Token);
                    await new WindowDiagnostics(window).CaptureChartDiagnosticsAsync(output, timeout.Token);
                    break;
                case "--examples-output":
                    await WindowDiagnostics.CaptureExamplesAsync(output, timeout.Token);
                    break;
                case "--compact-smoke-output":
                    await Task.Delay(TimeSpan.FromSeconds(4), timeout.Token);
                    await new WindowDiagnostics(window).CaptureCompactDiagnosticsAsync(output, timeout.Token);
                    break;
                case "--search-smoke-output":
                    await Task.Delay(TimeSpan.FromSeconds(8), timeout.Token);
                    var diagnostics = new WindowDiagnostics(window);
                    await diagnostics.CaptureSearchDiagnosticsAsync(output, timeout.Token);
                    await diagnostics.CaptureNarrowSearchDiagnosticsAsync(output, timeout.Token);
                    break;
                case "--snapshot-smoke-output":
                    await WindowDiagnostics.CaptureDesignFixtureAsync(output, timeout.Token);
                    await WindowDiagnostics.CapturePinsFixtureAsync(output, timeout.Token);
                    break;
                case "--feature-smoke-output":
                    await new WindowDiagnostics(window).CaptureFeatureDiagnosticsAsync(output, timeout.Token);
                    break;
                default:
                    await new WindowDiagnostics(window).CaptureDiagnosticAsync(output, timeout.Token);
                    break;
            }
        }
        catch (Exception ex)
        {
            exitCode = 1;
            Trace.TraceError("WinMon diagnostic validation failed: {0}", ex);
            await WriteFailureAsync(output, ex);
        }
        finally
        {
            await CloseAndShutdownAsync(window, exitCode);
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
            await WriteFailureAsync(output, ex);
        }
        finally
        {
            await CloseAndShutdownAsync(window, exitCode);
        }
    }

    /// <summary>Records a diagnostic failure, including a timeout, where the smoke script looks for it.</summary>
    private static Task WriteFailureAsync(string output, Exception error)
    {
        Directory.CreateDirectory(output);
        return File.WriteAllTextAsync(Path.Combine(output, "failure.txt"), error.ToString(), CancellationToken.None);
    }

    private async Task CloseAndShutdownAsync(Window window, int exitCode)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        await closed.Task;
        Shutdown(exitCode);
    }

    /// <inheritdoc/>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (e.Cancel) return;
        ResourceMonBridge.UninstallerOnExit = null;
        (MainWindow as MainWindow)?.SaveForSessionEnd();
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
            StartUninstaller();
            base.OnExit(e);
            Trace.TraceInformation("App.Exit code={0}", e.ApplicationExitCode);
        }
        finally
        {
            _log?.Dispose();
        }
    }

    /// <summary>Hand over to WinMon's uninstaller after a move to ResourceMon. It refuses while the mutex is held.</summary>
    private static void StartUninstaller()
    {
        if (ResourceMonBridge.UninstallerOnExit is not { } uninstaller) return;
        try
        {
            Process.Start(uninstaller)?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceError("WinMon could not start its uninstaller: {0}", ex);
        }
    }

    internal async Task RunServicesDiagnosticsAsync(MainWindow window, string output, string mode)
    {
        var exit = 0;
        // The Settings gallery may spend a second per render retrying native-caption activation before its
        // content fallback. Its growing desktop gallery needs more than the ordinary service smoke budget.
        using var timeout =
            new CancellationTokenSource(TimeSpan.FromSeconds(mode == "--capture-smoke-output" ? 90 : 60));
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
            await WriteFailureAsync(output, ex);
        }
        finally
        {
            await CloseAndShutdownAsync(window, exit);
        }
    }
}
