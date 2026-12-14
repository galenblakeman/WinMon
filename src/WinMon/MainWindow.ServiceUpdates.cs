using WinMon.Monitoring;
using WinMon.Updates;

namespace WinMon;

public partial class MainWindow
{
    private Task RestoreServicesAfterUpdateAsync() => UpdateRuntime.IsExpectedRestart
        ? ServiceSetupBatch.RunAsync(RestoreServicesAsync)
        : RestoreServicesAsync();

    private async Task RestoreServicesAsync()
    {
        InitializeNetworkMonitoring();
        InitializeCpuTemperatureMonitoring();
        await Task.WhenAll(_networkRestore ?? Task.CompletedTask, _cpuTemperatureRestore ?? Task.CompletedTask,
            RefreshBackgroundServiceAfterUpdateAsync());
    }
}
