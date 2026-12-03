using System.Reflection;
using System.ServiceProcess;
using NUnit.Framework;

namespace WinMon.SensorService.Tests;

[TestFixture]
public sealed class SensorServiceEntryTests
{
    [Test]
    public void ServiceEntryRejectsArguments()
    {
        Assert.That(Program.Main(["--console"]), Is.EqualTo(1));
    }

    [TestCase(PowerBroadcastStatus.Suspend)]
    [TestCase(PowerBroadcastStatus.ResumeAutomatic)]
    [TestCase(PowerBroadcastStatus.ResumeSuspend)]
    [TestCase(PowerBroadcastStatus.QuerySuspend)]
    public void InactiveServiceAcknowledgesPowerNotifications(PowerBroadcastStatus status)
    {
        using var service = new SensorMonitoringService();
        var handlePowerEvent = typeof(SensorMonitoringService).GetMethod("OnPowerEvent",
            BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Func<PowerBroadcastStatus, bool>>(service);

        Assert.That(handlePowerEvent(status), Is.True);
        Assert.That(service.ExitCode, Is.Zero);
    }

    [Test]
    public void StoppingAnInactiveServiceIsSafeAndCanBeRepeated()
    {
        using var service = new SensorMonitoringService();
        var stop = typeof(SensorMonitoringService).GetMethod("OnStop",
            BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Action>(service);

        stop();
        stop();

        Assert.That(service.ExitCode, Is.Zero);
    }
}
