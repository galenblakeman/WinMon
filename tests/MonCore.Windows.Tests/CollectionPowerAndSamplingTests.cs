using System.ServiceProcess;
using NUnit.Framework;
using WinMon.CollectionService;

namespace MonCore.Windows.Tests;

public sealed class CollectionPowerAndSamplingTests
{
    [Test]
    public void MachineSelectionIsStableAcrossEnumerationOrderAndSkipsSystemAndRemoteDrives()
    {
        (string, DriveType)[] drives = [(@"F:\", DriveType.Fixed), (@"c:\", DriveType.Fixed),
            (@"B:\", DriveType.Network), (@"D:\", DriveType.Fixed), (@"A:\", DriveType.Removable)];
        foreach (var order in new[] { drives, drives.Reverse().ToArray() })
            Assert.That(CollectionService.WindowsCollectionSamples.SelectSecondaryDrive(@"C:\", order),
                Is.EqualTo("D:"));
        Assert.That(CollectionService.WindowsCollectionSamples.SelectSecondaryDrive(@"C:\",
            [(@"C:\", DriveType.Fixed), (@"D:\", DriveType.CDRom)]), Is.Null);
    }

    [TestCase(PowerBroadcastStatus.ResumeAutomatic)]
    [TestCase(PowerBroadcastStatus.ResumeSuspend)]
    public void BothResumeNotificationsResumeSamplingAndConsumeTheResetOnce(PowerBroadcastStatus status)
    {
        var power = new CollectionPowerState();
        power.Observe(PowerBroadcastStatus.Suspend);
        Assert.That(power.IsSuspended, Is.True);
        Assert.That(power.TakeReset(), Is.False);
        power.Observe(status);
        Assert.Multiple(() =>
        {
            Assert.That(power.IsSuspended, Is.False);
            Assert.That(power.TakeReset(), Is.True);
            Assert.That(power.TakeReset(), Is.False);
        });
    }

    [Test]
    public void UnrelatedPowerNotificationDoesNotResumeTheSampler()
    {
        var power = new CollectionPowerState();
        power.Observe(PowerBroadcastStatus.Suspend);
        power.Observe(PowerBroadcastStatus.PowerStatusChange);
        Assert.That(power.IsSuspended, Is.True);
        Assert.That(power.TakeReset(), Is.False);
    }

    [Test]
    [Category("Integration")]
    public void ServiceSampleSourceSkipsSuspendedReadingsAndResetsItsNativeBaselineOnResume()
    {
        var power = new CollectionPowerState();
        using var sampler = new CollectionService.WindowsCollectionSamples(power);
        var expectedDrive = CollectionService.WindowsCollectionSamples.SelectSecondaryDrive(
            Path.GetPathRoot(Environment.SystemDirectory)!,
            DriveInfo.GetDrives().Select(d => (d.Name, d.DriveType))) ?? "";
        var first = sampler.Read()!;
        var second = sampler.Read()!;
        power.Observe(PowerBroadcastStatus.Suspend);
        Assert.That(sampler.Read(), Is.Null);
        power.Observe(PowerBroadcastStatus.ResumeAutomatic);
        var resumed = sampler.Read()!;
        Assert.Multiple(() =>
        {
            Assert.That(first.Resources.SecondaryDiskName, Is.EqualTo(expectedDrive));
            Assert.That(resumed.Resources.SecondaryDiskName, Is.EqualTo(expectedDrive));
            Assert.That(first.IsGap, Is.True);
            Assert.That(first.IntervalSeconds, Is.Zero);
            Assert.That(second.MonotonicTimestamp, Is.GreaterThan(first.MonotonicTimestamp));
            Assert.That(first.Processes, Is.Empty);
            Assert.That(second.Processes, Is.Empty);
            Assert.That(resumed.IsGap, Is.True);
            Assert.That(resumed.IntervalSeconds, Is.Zero);
            Assert.That(resumed.Processes, Is.Empty);
        });
    }
}
