using WinMon.PerformanceTests;
using WinMon.Stress;

namespace WinMon;

internal enum StartupMode
{
    Monitor,
    StressWorker,
    ServiceAction,
    ApplyUpdate,
    ServicesDiagnostic,
    DashboardDiagnostic,
    Profile,
    StressDiagnostic,
    BenchmarkDiagnostic,
    PerformanceTests,
    Stress,
    NetworkSpeed,
    MemorySpeed,
    DiskSpeed,
    InstallNetwork,
    InstallSensors,
    InstallCollection,
    UninstallServices,
    UninstallServicesAndHistory
}

public partial class App
{
    internal static StartupMode GetStartupMode(string[] args)
    {
        if (args is not [string command, ..]) return StartupMode.Monitor;
        if (command == StressWorker.Argument) return StartupMode.StressWorker;
        if (command == "--profile-output" && args.Length >= 2) return StartupMode.Profile;
        return StartupCommands.Exact.TryGetValue(command, out var match) && match.ArgumentCount == args.Length
            ? match.Mode
            : StartupMode.Monitor;
    }

    // Keep command lookup initialization off the ordinary no-argument startup path.
    private static class StartupCommands
    {
        internal static readonly Dictionary<string, (int ArgumentCount, StartupMode Mode)> Exact =
            new(StringComparer.Ordinal)
            {
                ["--service-action"] = (5, StartupMode.ServiceAction),
                ["--apply-update"] = (3, StartupMode.ApplyUpdate),
                ["--services-smoke-output"] = (2, StartupMode.ServicesDiagnostic),
                ["--usage-smoke-output"] = (2, StartupMode.ServicesDiagnostic),
                ["--capture-smoke-output"] = (2, StartupMode.ServicesDiagnostic),
                ["--connections-smoke-output"] = (2, StartupMode.ServicesDiagnostic),
                ["--smoke-output"] = (2, StartupMode.DashboardDiagnostic),
                ["--feature-smoke-output"] = (2, StartupMode.DashboardDiagnostic),
                ["--pop-out-smoke-output"] = (2, StartupMode.DashboardDiagnostic),
                ["--snapshot-smoke-output"] = (2, StartupMode.DashboardDiagnostic),
                ["--search-smoke-output"] = (2, StartupMode.DashboardDiagnostic),
                ["--compact-smoke-output"] = (2, StartupMode.DashboardDiagnostic),
                ["--examples-output"] = (2, StartupMode.DashboardDiagnostic),
                ["--chart-smoke-output"] = (2, StartupMode.DashboardDiagnostic),
                ["--gauges-smoke-output"] = (2, StartupMode.DashboardDiagnostic),
                ["--stress-smoke-output"] = (2, StartupMode.StressDiagnostic),
                ["--network-speed-smoke-output"] = (2, StartupMode.BenchmarkDiagnostic),
                ["--memory-speed-smoke-output"] = (2, StartupMode.BenchmarkDiagnostic),
                ["--disk-speed-smoke-output"] = (2, StartupMode.BenchmarkDiagnostic),
                [PerformanceTestsWindow.Argument] = (1, StartupMode.PerformanceTests),
                ["--stress-test"] = (1, StartupMode.Stress),
                ["--network-speed-test"] = (1, StartupMode.NetworkSpeed),
                ["--memory-speed-test"] = (1, StartupMode.MemorySpeed),
                ["--disk-speed-test"] = (1, StartupMode.DiskSpeed),
                ["--install-network-service"] = (1, StartupMode.InstallNetwork),
                ["--install-sensor-service"] = (1, StartupMode.InstallSensors),
                ["--install-collection-service"] = (1, StartupMode.InstallCollection),
                ["--uninstall-services"] = (1, StartupMode.UninstallServices),
                ["--uninstall-services-and-history"] = (1, StartupMode.UninstallServicesAndHistory)
            };
    }
}
