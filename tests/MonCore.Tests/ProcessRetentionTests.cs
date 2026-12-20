using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
public sealed class ProcessRetentionTests
{
    [Test]
    public void Compact_PreservesEachRetentionReasonAndInputOrder()
    {
        var active = new[]
        {
            Idle(2) with { HasHadAppWindow = true },
            Idle(4) with { HasAppWindow = true },
            Idle(6) with { CpuAvailable = false },
            Idle(8) with { CpuPercent = 0.1 },
            Idle(10) with { IoBytesPerSecond = 1 },
            Idle(12) with { GpuPercent = 0 },
            Idle(14) with { ReadIoBytesPerSecond = 1 },
            Idle(15) with { WriteIoBytesPerSecond = 1 }
        };
        var pinned = Idle(3);
        var large = Idle(1) with { WorkingSetBytes = 50, ThreadCount = 50, HandleCount = 50 };
        var tiedWorkingSet = Idle(5) with { WorkingSetBytes = 50 };
        var tiedThreads = Idle(7) with { ThreadCount = 50 };
        var tiedHandles = Idle(9) with { HandleCount = 50 };
        var dropped = Idle(11);
        var missing = Idle(13) with { WorkingSetBytes = null, ThreadCount = null, HandleCount = null };
        ProcessUsage[] processes =
            [large, .. active, pinned, tiedWorkingSet, dropped, tiedThreads, missing, tiedHandles];
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 0, processes, 0) { CompactedProcesses = 4 };
        var visited = new List<ProcessUsage>();

        var compacted = ProcessRetention.Compact(sample, 1, process =>
        {
            visited.Add(process);
            return ReferenceEquals(process, pinned);
        });

        Assert.Multiple(() =>
        {
            Assert.That(visited, Is.EqualTo(processes));
            ProcessUsage[] expected = [large, .. active, pinned, tiedWorkingSet, tiedThreads, tiedHandles];
            Assert.That(compacted.Processes, Is.EqualTo(expected));
            Assert.That(compacted.CompactedProcesses, Is.EqualTo(6));
        });
    }

    [TestCase(1, false)]
    [TestCase(0, true)]
    public void Compact_ReturnsOriginalWithoutInvokingRetentionWhenBypassed(int count, bool retainAll)
    {
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 0, [Idle(1)], 0);
        var compacted = ProcessRetention.Compact(sample, count, _ => throw new InvalidOperationException(), retainAll);
        Assert.That(compacted, Is.SameAs(sample));
    }

    [Test]
    public void Compact_ReturnsOriginalWhenEveryProcessTiesAtTheCutoff()
    {
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 0, [Idle(2), Idle(1)], 0);
        Assert.That(ProcessRetention.Compact(sample, 1), Is.SameAs(sample));
    }

    private static ProcessUsage Idle(int id)
    {
        return new ProcessUsage(id, id, "worker.exe", 0, 1)
        {
            ThreadCount = 1,
            HandleCount = 1
        };
    }
}
