using System.Windows;
using WinMon.Controls;
using WinMon.DiskSpeed;
using WinMon.MemorySpeedTest;
using WinMon.PerformanceTests;
using WinMon.Preferences;
using WinMon.SpeedTest;
using WinMon.Stress;

namespace WinMon;

public partial class App
{
    internal static bool IsDiagnosticMode(StartupMode mode)
    {
        return mode is StartupMode.ServicesDiagnostic or StartupMode.DashboardDiagnostic or StartupMode.Profile or
            StartupMode.StressDiagnostic or StartupMode.BenchmarkDiagnostic;
    }

    private Task StartDiagnosticAsync(StartupEventArgs e, StartupMode mode)
    {
        switch (mode)
        {
            case StartupMode.ServicesDiagnostic:
                StartServicesDiagnostic(e);
                break;
            case StartupMode.DashboardDiagnostic:
                StartDashboardDiagnostic(e);
                break;
            case StartupMode.Profile:
                StartProfile(e);
                break;
            case StartupMode.StressDiagnostic:
                return StartStressDiagnosticAsync(e);
            case StartupMode.BenchmarkDiagnostic:
                return StartBenchmarkDiagnosticAsync(e);
        }

        return Task.CompletedTask;
    }

    private void StartServicesDiagnostic(StartupEventArgs e)
    {
        var servicesOutput = e.Args[1];
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        base.OnStartup(e);
        var window = new MainWindow(true);
        MainWindow = window;
        window.Show();
        _ = RunServicesDiagnosticsAsync(window, Path.GetFullPath(servicesOutput), e.Args[0]);
    }

    private void StartDashboardDiagnostic(StartupEventArgs e)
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
            e.Args[0] == "--chart-smoke-output", e.Args[0] == "--gauges-smoke-output",
            e.Args[0] == "--pop-out-smoke-output");
    }

    private void StartProfile(StartupEventArgs e)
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
    }

    private async Task StartStressDiagnosticAsync(StartupEventArgs e)
    {
        var stressOutput = e.Args[1];
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        base.OnStartup(e);
        var smokePreferences = new MonitorPreferences { Theme = "Dark" };
        ApplicationTheme.Apply(smokePreferences);
        var stress = new StressTestView(smokePreferences);
        var host = new PerformanceTestsWindow(smokePreferences, PerformanceTestKind.Stress, stress);
        MainWindow = host;
        host.Show();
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
    }

    private async Task StartBenchmarkDiagnosticAsync(StartupEventArgs e)
    {
        var speedOutput = e.Args[1];
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        base.OnStartup(e);
        var output = Path.GetFullPath(speedOutput);
        try
        {
            switch (e.Args[0])
            {
                case "--memory-speed-smoke-output":
                    await MemorySpeedTestView.RunSmokeAsync(output);
                    break;
                case "--disk-speed-smoke-output":
                    await DiskSpeedTestView.RunSmokeAsync(output);
                    break;
                default:
                    await SpeedTestView.RunSmokeAsync(output);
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
    }
}
