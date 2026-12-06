using MonCore.Headless;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Cli;

internal static class ReportSampling
{
    internal static async Task<NetworkTrafficState> Run(Func<IFrameSource> source, bool network, int historyLength,
        TimeSpan? duration, Func<MonitorSession, MonitorSample, bool> observe, CancellationToken token,
        bool diskTemperatures = false)
    {
        var platform = new WindowsHeadlessCollectorProvider(source);
        var traffic = await HeadlessReportRunner.RunAsync(platform.CreateSource, platform.IdentityPolicy, historyLength,
            duration, observe, token, network ? platform.CreateTraffic : null,
            diskTemperatures);
        return traffic is null ? NetworkTrafficState.NotStarted : Enum.Parse<NetworkTrafficState>(traffic.Value.State);
    }
}
