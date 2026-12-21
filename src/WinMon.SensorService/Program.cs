using System.Security.Principal;
using System.ServiceProcess;
using MonCore.Windows.Diagnostics;
using MonCore.Windows.Monitoring;

namespace WinMon.SensorService;

internal static class Program
{
    internal static int Main(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (args.Length != 0 || identity.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) != true)
        {
            Console.Error.WriteLine(
                "This executable must be started by SCM as the provisioned LocalSystem sensor service.");
            return 1;
        }

        using var log = DiagnosticLog.StartService("SensorService");
        using var service = new SensorMonitoringService();
        ServiceBase.Run(service);
        return service.ExitCode;
    }
}

internal sealed class SensorMonitoringService : ServiceBase
{
    internal readonly ProtectedServiceHost<SensorCollectorManager> Host;

    internal SensorMonitoringService()
    {
        ServiceName = SensorServiceProtocol.ServiceName;
        CanStop = true;
        CanShutdown = true;
        CanHandlePowerEvent = true;
        AutoLog = false;
        Host = new(ProtectedServiceEndpoints.Sensor, "Sensor",
            (collectors, suspended, token) => collectors.SetSuspendedAsync(suspended, token), Stop);
    }

    protected override void OnStart(string[] args)
    {
        Host.Start(users => new SensorCollectorManager(users, () => new LibreHardwareMonitorProvider(),
                nvmeHealth: new NvmeHealthSampler(WindowsNvmeHealth.DiscoverVolumes, WindowsNvmeHealth.ReadVolumes)),
            (users, collectors) =>
                new SensorPipeServer(users, collectors.SubscribeAsync, collectors.Snapshot).RunAsync);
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
