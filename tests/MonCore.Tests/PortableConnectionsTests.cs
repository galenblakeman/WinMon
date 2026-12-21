using System.Diagnostics;
using System.Net;
using NUnit.Framework;
using MonCore.Monitoring;

namespace MonCore.Tests;

[TestFixture]
public sealed class PortableConnectionsTests
{
    [Test]
    public void ThinConnectionHistoryKeepsOwnersWithoutRetainingProcessFrames()
    {
        var owner = new ProcessUsage(42, 123, "app", 0) { LifetimeDomain = ProcessLifetimeIdentity.UnixMicroseconds,
            ImagePath = "/App", StartedAtUtc = DateTimeOffset.UnixEpoch };
        var sample = new MonitorSample(DateTimeOffset.UtcNow, 0, [owner], 0, MonotonicTimestamp: Stopwatch.Frequency);
        var session = new MonitorSession(() => throw new NotSupportedException(), () => new SamplingOptions(), action => action(),
            retainConnectionProcessSamples: false);
        var endpoint = new NetworkConnection(42, 123, TransportProtocol.Tcp, new(IPAddress.Loopback, 1234)) { LifetimeDomain = owner.LifetimeDomain };
        session.Record(sample, sample, connections: new([endpoint], new(true), new(true)) { LifetimeDomain = owner.LifetimeDomain });
        var capture = session.Connections.Find(sample)!;
        Assert.That(capture.Sample.Processes, Is.Empty);
        Assert.That(capture.Owners.Single().Identity, Is.EqualTo(owner.Identity));
        Assert.That(capture.Owners.Single().StartedAtUtc, Is.EqualTo(owner.StartedAtUtc));
        Assert.That(session.History.Latest!.Processes, Has.Count.EqualTo(1));
    }

    [Test]
    [Category("Integration")]
    public void PortableCsvPreservesDomainCoverageAndChoosesOnlyTheExactOwner()
    {
        var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid() + ".csv");
        var mac = new ProcessUsage(42, 123, "mac", 0) { LifetimeDomain = ProcessLifetimeIdentity.UnixMicroseconds };
        var windows = mac with { LifetimeDomain = ProcessLifetimeIdentity.WindowsFileTime, Name = "windows" };
        var endpoint = new NetworkConnection(42, 123, TransportProtocol.Udp, new(IPAddress.IPv6Loopback, 4321)) { LifetimeDomain = mac.LifetimeDomain };
        var frame = new NetworkConnectionsFrame([endpoint], new(true), new(true)) { LifetimeDomain = mac.LifetimeDomain, Incomplete = true,
            UnavailableProcesses = 5, UnavailableSockets = 2, LimitReached = true };
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 0, [], 0);
        try
        {
            CsvExport.Write(file, CsvExportKind.Connections, [], [], sample.Timestamp, 0, 0,
                connections: [new(sample, frame, [windows, mac], null), new(sample, frame with { Connections = [] }, [], null)]);
            var rows = File.ReadAllLines(file);
            Assert.That(rows[0], Does.Contain("lifetime_domain").And.Contain("observation_incomplete"));
            Assert.That(rows[1], Does.Contain(",mac,").And.Not.Contain("windows"));
            Assert.That(rows[1], Does.EndWith(",UnixMicroseconds,true,5,2,true"));
            Assert.That(rows[2], Does.EndWith(",UnixMicroseconds,true,5,2,true"));
            Assert.That(rows.All(row => row.Split(',').Length == 18), Is.True);
        }
        finally { File.Delete(file); }
    }
}
