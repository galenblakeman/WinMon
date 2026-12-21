using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

public sealed class ResourceTrendSnapshotTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public void ChangingTheCurrentMinutePreservesPreviouslyPublishedBucketsAndClosedMinutes()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Reading(1, 10));
        archive.Add(Reading(61, 20));
        var before = archive.Snapshot();
        archive.Add(Reading(63, 30));
        var after = archive.Snapshot();
        Assert.That(after.Buckets[0], Is.SameAs(before.Buckets[0]));
        Assert.That(after.Buckets[1], Is.Not.SameAs(before.Buckets[1]));
        Assert.That(before.Buckets[1].Values[ResourceTrendMetric.Cpu].Average, Is.EqualTo(20));
        Assert.That(after.Buckets[1].Values[ResourceTrendMetric.Cpu].Average, Is.EqualTo(25));
        var values = (IDictionary<ResourceTrendMetric, ResourceTrendValue>)after.Buckets[0].Values;
        Assert.Throws<NotSupportedException>(() => values.Clear());
        after.Buckets[0] = after.Buckets[1];
        Assert.That(archive.Snapshot().Buckets[0].StartUtc, Is.EqualTo(Start));
    }

    [Test]
    public void RestartAndDeviceChangeInvalidateTheCurrentSnapshotWithoutChangingPriorPublications()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Reading(1, 10));
        var before = archive.Snapshot();
        archive.BreakContinuity();
        archive.Add(Reading(3, 20) with
        {
            Resources = new() { NetworkId = "second", NetworkName = "Second", ReceiveBytesPerSecond = 200 }
        });
        var after = archive.Snapshot();
        Assert.That(before.Buckets[0].Values[ResourceTrendMetric.Cpu].Break, Is.EqualTo(ResourceTrendBreak.None));
        Assert.That(after.Buckets[0].Values[ResourceTrendMetric.Cpu].Break, Is.EqualTo(ResourceTrendBreak.CollectionRestart));
        Assert.That(before.Buckets[0].Values[ResourceTrendMetric.Receive].DeviceId, Is.EqualTo("first"));
        Assert.That(after.Buckets[0].Values[ResourceTrendMetric.Receive].Break, Is.EqualTo(ResourceTrendBreak.ResourceChanged));
    }

    [Test]
    public void ProbeArraysRemainIndependentAndLaterProbeReadingsAppearInNewSnapshots()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Reading(1, 10) with { Resources = new() { NetworkProbe = new("router.example", NetworkProbeOutcome.Reply, 12) } });
        var before = archive.Snapshot();
        var second = archive.Snapshot();
        // Probed minutes reuse their frozen values instead of rebuilding them for every snapshot.
        Assert.That(second.Buckets[0].Values, Is.SameAs(before.Buckets[0].Values));
        before.Buckets[0].NetworkProbes![0] = new("altered.example", 1, 0, 0, 0, null);
        Assert.That(second.Buckets[0].NetworkProbes![0].Target, Is.EqualTo("router.example"));
        archive.Add(Reading(3, 20) with { Resources = new() { NetworkProbe = new("router.example", NetworkProbeOutcome.Reply, 18) } });
        var after = archive.Snapshot();
        Assert.That(after.Buckets[0].NetworkProbes![0].Replies, Is.EqualTo(2));
        Assert.That(after.Buckets[0].Values[ResourceTrendMetric.Cpu].Average, Is.EqualTo(15));
        Assert.That(second.Buckets[0].NetworkProbes![0].Replies, Is.EqualTo(1));
    }

    private static MonitorSample Reading(int second, double cpu) => new(Start.AddSeconds(second), cpu, [], 0)
    {
        IntervalSeconds = 1,
        Resources = new() { NetworkId = "first", NetworkName = "First", ReceiveBytesPerSecond = 100 }
    };
}
