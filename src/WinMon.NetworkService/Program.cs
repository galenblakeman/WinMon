using System.Diagnostics;
using System.Security.Principal;
using System.ServiceProcess;
using MonCore.Windows.Diagnostics;
using MonCore.Windows.Monitoring;

namespace WinMon.NetworkService;

internal static class Program
{
    internal static int Main(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (args.Length != 0 || identity.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) != true)
        {
            Console.Error.WriteLine(
                "This executable must be started by SCM as the provisioned LocalSystem network service.");
            return 1;
        }

        using var log = DiagnosticLog.StartService();
        Trace.TraceInformation("Service.ProcessStart version={0} runtime={1} windows={2}",
            typeof(Program).Assembly.GetName().Version!, Environment.Version, Environment.OSVersion.Version);
        using var service = new NetworkMonitoringService();
        ServiceBase.Run(service);
        return service.ExitCode;
    }
}

internal sealed class NetworkMonitoringService : ServiceBase
{
    internal readonly ProtectedServiceHost<NetworkCollectorManager> Host;

    internal NetworkMonitoringService()
    {
        ServiceName = NetworkServiceProtocol.ServiceName;
        CanStop = true;
        CanShutdown = true;
        CanHandlePowerEvent = true;
        AutoLog = false;
        Host = new(ProtectedServiceEndpoints.Network, "Network",
            (collectors, suspended, token) => collectors.SetSuspendedAsync(suspended, token), Stop);
    }

    protected override void OnStart(string[] args)
    {
        Host.Start(users => new NetworkCollectorManager(users, () => new EtwNetworkCollector(users)),
            (users, collectors) =>
                new NetworkPipeServer(users, collectors.SubscribeAsync, collectors.Snapshot).RunAsync);
    }

    protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
    {
        if (powerStatus is PowerBroadcastStatus.Suspend or PowerBroadcastStatus.ResumeAutomatic
            or PowerBroadcastStatus.ResumeSuspend)
            Host.SetSuspended(powerStatus == PowerBroadcastStatus.Suspend);
        return true;
    }

    protected override void OnShutdown()
    {
        OnStop();
    }

    protected override void OnStop()
    {
        Host.Stop();
        if (Host.Failed) ExitCode = 1;
    }
}
