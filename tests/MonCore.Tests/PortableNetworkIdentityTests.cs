using System.Net;
using NUnit.Framework;
using MonCore.Monitoring;

namespace MonCore.Tests;

[TestFixture]
public sealed class PortableNetworkIdentityTests
{
    [Test]
    public void OptionalNetworkIdentityMetadataPreservesTheWindowsWireShape()
    {
        var windows = new ProcessNetworkReading(42, 100, 1, 2, 3, 4);
        var json = System.Text.Json.JsonSerializer.Serialize(windows);
        Assert.That(json, Does.Not.Contain("Identity"));
        Assert.That(json, Does.Not.Contain("LifetimeDomain"));
        Assert.That(json, Does.Not.Contain("ImagePath"));
        var portable = windows with { LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds, ImagePath = "/App" };
        var restored = System.Text.Json.JsonSerializer.Deserialize<ProcessNetworkReading>(
            System.Text.Json.JsonSerializer.Serialize(portable))!;
        Assert.That(restored.Identity, Is.EqualTo(portable.Identity));
        Assert.That(restored.ImagePath, Is.EqualTo("/App"));
    }

    [Test]
    public void TrafficKeepsDomainsSeparateAcrossSnapshotsAndCounterTotals()
    {
        var generation = Guid.NewGuid();
        var windows = new ProcessNetworkReading(42, 100, 100, 200, 3, 4);
        var mac = windows with { LifetimeDomain = ProcessLifetimeIdentity.UnixMicroseconds };
        var session = new ProcessNetworkSession();
        ProcessNetworkSnapshot Snapshot(int sequence, params ProcessNetworkReading[] readings) =>
            new(generation, sequence, sequence * 100, 10, (sequence - 1) * 100, sequence * 100,
                ProcessNetworkQuality.None, 0, 0, readings);
        session.Add(Snapshot(1, windows, mac), 100);
        var frame = session.Add(Snapshot(2, windows with { ReceivedBytes = 120 }, mac with { ReceivedBytes = 180 }), 200);
        Assert.That(frame.Processes.Select(r => r.Identity).Distinct().Count(), Is.EqualTo(2));
        Assert.That(frame.Processes.Single(r => r.Identity == mac.Identity).ReceivedBytes, Is.EqualTo(80));
        // Duplicate snapshots must also preserve the domain when checking current rates.
        var duplicate = session.Add(Snapshot(2, windows, mac), 200);
        Assert.That(duplicate.CurrentLifetimes, Does.Contain(mac.Identity));
        var sample = new MonitorSample(DateTimeOffset.UtcNow, 0, [], 0);
        var capture = new ConnectionCapture(sample, null, [], frame);
        var totals = ConnectionTrafficTotals.Build([], capture, 0);
        Assert.That(totals.Sum([mac.Identity]), Is.EqualTo((80L, 0L)));
        Assert.That(totals.Sum([windows.Identity]), Is.EqualTo((20L, 0L)));
    }

    [Test]
    public void CallersWithoutConnectionCollectionDoNotRetainDuplicateProcessHistory()
    {
        var session = new MonitorSession(() => throw new NotSupportedException(), () => new SamplingOptions(),
            action => action(), retainConnectionHistory: false);
        var sample = new MonitorSample(DateTimeOffset.UtcNow, 0, [new(42, 100, "mac", 0)], 0);
        session.Record(sample, sample);
        Assert.That(session.History.Samples, Has.Count.EqualTo(1));
        Assert.That(session.Connections.Captures, Is.Empty);
    }

    [Test]
    public void ConnectionHistoryAssociatesOnlyTheExactPortableLifetime()
    {
        var mac = new ProcessUsage(42, 100, "mac", 0) { LifetimeDomain = ProcessLifetimeIdentity.UnixMicroseconds };
        var windows = mac with { LifetimeDomain = ProcessLifetimeIdentity.WindowsFileTime, Name = "windows" };
        var sample = new MonitorSample(DateTimeOffset.UtcNow, 0, [windows, mac], 0);
        var endpoint = new NetworkConnection(42, 100, TransportProtocol.Tcp, new IPEndPoint(IPAddress.Loopback, 1234))
            { LifetimeDomain = mac.LifetimeDomain };
        var session = new MonitorSession(() => throw new NotSupportedException(), () => new SamplingOptions(), action => action());
        session.Record(sample, sample, connections: new([endpoint], NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success));
        Assert.That(session.Connections.Latest!.Owners.Single().Identity, Is.EqualTo(mac.Identity));
    }
}
