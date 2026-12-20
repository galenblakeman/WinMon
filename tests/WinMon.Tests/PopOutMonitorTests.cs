using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;

namespace WinMon.Tests;

[TestFixture]
public sealed class PopOutMonitorTests
{
    [Test]
    public void ProcessHistoryIgnoresOtherLifetimesAndOnlyLiveEvidenceCanMarkExit()
    {
        var owner = Process(14, 20, 9);
        var replacement = Process(14, 30, 80);
        var target = PopOutTarget.ForProcess(owner, false, "Browser");
        var before = PopOutReading.Observe(target, Sample(replacement), false, null, null);
        var current = PopOutReading.Observe(target, Sample(owner, Process(90, 21, 72)), true, null, null);
        var exited = PopOutReading.Observe(target, Sample(replacement) with { UnavailableProcesses = 3 },
            true, null, null);
        var gap = PopOutReading.Observe(target, Sample() with { IsGap = true }, true, null, null);
        Assert.Multiple(() =>
        {
            Assert.That(before.Exited, Is.False);
            Assert.That(before.Chart.TotalCpuPercent, Is.Null);
            Assert.That(current.Chart.TotalCpuPercent, Is.EqualTo(9));
            Assert.That(exited.Exited, Is.True);
            Assert.That(exited.Chart.TotalCpuPercent, Is.Null);
            Assert.That(gap.Exited, Is.False);
        });
    }

    [Test]
    public void AppUsesMatchingExecutableMembersAndDoesNotDeriveAdapterOrDriveUtilization()
    {
        var first = Process(14, 20, 9);
        var second = Process(15, 21, 6) with { ImagePath = first.ImagePath.ToUpperInvariant() };
        var another = Process(16, 22, 72) with { ImagePath = @"C:\Other\browser.exe" };
        var target = PopOutTarget.ForProcess(first, true, "Browser");
        var network = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.Provisional,
            [new(14, 20, 0, 0, 50, 25), new(15, 21, 0, 0, 150, 75), new(16, 22, 0, 0, 900, 800)]);
        var reading = PopOutReading.Observe(target, Sample(first, second, another), true, null, network);
        Assert.Multiple(() =>
        {
            Assert.That(reading.ProcessCount, Is.EqualTo(2));
            Assert.That(reading.Chart.TotalCpuPercent, Is.EqualTo(15));
            Assert.That(reading.Chart.Resources.MemoryPercent, Is.EqualTo(5));
            Assert.That(reading.Chart.Resources.GpuPercent, Is.EqualTo(10));
            Assert.That(reading.IoRate, Is.EqualTo(400));
            Assert.That(reading.Chart.Resources.DiskActivePercent, Is.Null);
            Assert.That(reading.Chart.Resources.ReceiveBytesPerSecond, Is.EqualTo(200));
            Assert.That(reading.Chart.Resources.SendBytesPerSecond, Is.EqualTo(100));
            Assert.That(reading.Chart.Resources.NetworkPercent, Is.Null);
        });
    }

    [Test]
    public void ServiceUsesSelectedScopeAndDropsMetricsWhenTheHostIsShared()
    {
        var host = Process(14, 20, 9);
        var worker = Process(15, 21, 6);
        var sample = Sample(host, worker);
        var service = new ServiceObservation("Agent", "Build Agent", 4, 14, 0);
        var group = new ServiceGroup("host", [service], host, [host, worker]);
        var frame = new ServiceFrame(sample, [group]);
        var target = new PopOutTarget(PopOutTargetKind.Service, "agent", service.DisplayName, service.Name);
        var hostOnly = PopOutReading.Observe(target, sample, true, frame, null);
        var combined = PopOutReading.Observe(target with { IncludeWorkers = true }, sample, true, frame, null);
        var shared = PopOutReading.Observe(target, sample, true,
            new ServiceFrame(sample, [group with { Services = [service, service with { Name = "Other" }] }]), null);
        Assert.Multiple(() =>
        {
            Assert.That(hostOnly.Chart.TotalCpuPercent, Is.EqualTo(9));
            Assert.That(combined.Chart.TotalCpuPercent, Is.EqualTo(15));
            Assert.That(shared.SharedHost, Is.True);
            Assert.That(shared.Service, Is.EqualTo(service));
            Assert.That(shared.Chart.TotalCpuPercent, Is.Null);
            Assert.That(shared.Chart.Resources.MemoryPercent, Is.Null);
        });
    }

    [Test]
    public void UnavailableReadingsAreDistinctFromMeasuredZero()
    {
        var process = Process(14, 20, 0) with { GpuPercent = 0 };
        var target = PopOutTarget.ForProcess(process, false, "Browser");
        var network = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.Incomplete, [new(14, 20, 0, 0, 0, 0)]);
        var reading = PopOutReading.Observe(target, Sample(process), true, null, network);
        var missingCpu = PopOutReading.Observe(target, Sample(process with { CpuAvailable = false }),
            true, null, network);
        Assert.Multiple(() =>
        {
            Assert.That(reading.Chart.TotalCpuPercent, Is.Zero);
            Assert.That(reading.Chart.Resources.GpuPercent, Is.Zero);
            Assert.That(reading.Chart.Resources.ReceiveBytesPerSecond, Is.Null);
            Assert.That(missingCpu.Chart.TotalCpuPercent, Is.Null);
        });
    }

    private static ProcessUsage Process(int pid, long lifetime, double cpu)
    {
        return new ProcessUsage(pid, lifetime, "browser.exe", cpu, IoBytesPerSecond: 200)
        {
            PrivateBytes = 50, ImagePath = @"C:\Apps\browser.exe", GpuPercent = 5, GpuId = "gpu0", GpuEngine = "3D"
        };
    }

    private static MonitorSample Sample(params ProcessUsage[] processes)
    {
        return new MonitorSample(DateTimeOffset.UnixEpoch, 95, processes, 0)
        {
            Resources = new ResourceSample
            {
                CommitLimitBytes = 2000, DiskActivePercent = 48, LinkBitsPerSecond = 1_000_000_000
            }
        };
    }
}
