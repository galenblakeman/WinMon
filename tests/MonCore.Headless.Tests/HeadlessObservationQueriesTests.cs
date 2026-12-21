using System.Collections;
using System.Net;
using MonCore.Headless;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Headless.Tests;

[TestFixture]
public sealed class HeadlessObservationQueriesTests
{
    [Test]
    public void ProcessAndConnectionQueriesRequireTheCompleteLifetimeDomain()
    {
        var windows = Process(9, 100, ProcessLifetimeDomain.WindowsFileTime);
        var unix = Process(9, 100, ProcessLifetimeDomain.UnixMicroseconds);
        var sample = Sample(10, [windows, unix]);
        var frame = new CapturedFrame(sample)
        {
            Connections = new NetworkConnectionsFrame(
                [Connection(9, 100, ProcessLifetimeDomain.WindowsFileTime, 80),
                    Connection(9, 100, ProcessLifetimeDomain.UnixMicroseconds, 81)],
                NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success)
        };

        var details = HeadlessQueries.GetProcessDetails(sample, 9, unix.Identity);
        var selected = HeadlessQueries.GetConnections(frame, 9, unix.Identity, 1);
        Assert.Multiple(() =>
        {
            // Details preserves the existing first-PID selection contract.
            Assert.That(details.Status, Is.EqualTo(LifetimeQueryStatus.IdentityMismatch));
            Assert.That(selected.Status, Is.EqualTo(LifetimeQueryStatus.Ok));
            Assert.That(selected.Connections, Has.Count.EqualTo(1));
            Assert.That(selected.Connections[0].Connection.LocalEndpoint.Port, Is.EqualTo(81));
            Assert.That(selected.Connections[0].Owner?.Identity, Is.EqualTo(unix.Identity));
            Assert.That(selected.Truncated, Is.False);
        });
    }

    [Test]
    public void ConnectionQueryFindsEachOwnerOnceAndPreservesFirstMatchAndTruncation()
    {
        var first = Process(9, 100, ProcessLifetimeDomain.UnixMicroseconds);
        var otherDomain = Process(9, 100, ProcessLifetimeDomain.WindowsFileTime);
        var owners = new CountingProcesses([otherDomain, first, first with { Name = "duplicate" }]);
        var endpoint = Connection(9, 100, ProcessLifetimeDomain.UnixMicroseconds, 80);
        var frame = new CapturedFrame(Sample(10, owners))
        {
            Connections = new NetworkConnectionsFrame(
                [endpoint, endpoint with { ProcessCreationTicks = null }, endpoint, endpoint],
                NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success)
        };

        var result = HeadlessQueries.GetConnections(frame, null, null, 3);
        Assert.Multiple(() =>
        {
            Assert.That(result.Truncated, Is.True);
            Assert.That(result.Connections.Select(row => row.Owner), Is.EqualTo(new[] { first, null, first }));
            Assert.That(owners.Visits, Is.EqualTo(2));
        });
    }

    [Test]
    public void UsageQueryCannotSearchPrivateExecutablePaths()
    {
        var app = new AppUsage("key", "Visible", "/private/secret", "Public app", "", 12, 5, null,
            1, 1, true, null);
        var frame = new PublishedFrame(1, new CapturedFrame(Sample(10, [])), 0);
        var usage = new PublishedUsage(frame, [app], DateTimeOffset.UnixEpoch, 20);

        var hidden = HeadlessQueries.GetUsage(usage, 0, "secret", 20);
        var visible = HeadlessQueries.GetUsage(usage, 0, "Public", 20);
        Assert.Multiple(() =>
        {
            Assert.That(hidden.Apps, Is.Empty);
            Assert.That(visible.Apps, Has.Count.EqualTo(1));
            Assert.That(visible.MachineBusyTicks, Is.EqualTo(20));
            Assert.That(visible.SinceUtc, Is.EqualTo(DateTimeOffset.UnixEpoch));
        });
    }

    [Test]
    public void HistoryQueryDoesNotFollowReusedPidOrConvertItsStartToken()
    {
        var original = Process(9, 100, ProcessLifetimeDomain.UnixMicroseconds);
        var reused = Process(9, 200, ProcessLifetimeDomain.UnixMicroseconds);
        var retained = new[]
        {
            new PublishedFrame(1, new CapturedFrame(Sample(10, [original])), 1),
            new PublishedFrame(2, new CapturedFrame(Sample(11, [reused])), 2)
        };

        var result = HeadlessQueries.ReadPerformanceHistory(retained,
            DateTimeOffset.UnixEpoch.AddSeconds(12), 3, ProcessSort.Cpu, 5,
            ProcessIdentityPolicy.ExactPaths, original.Identity);
        Assert.Multiple(() =>
        {
            Assert.That(result.Points, Has.Count.EqualTo(2));
            Assert.That(result.Points[0].Processes.Single().Identity, Is.EqualTo(original.Identity));
            Assert.That(result.Points[1].Processes, Is.Empty);
            Assert.That(result.TargetObserved, Is.True);
            Assert.That(result.RetainedStartUtc, Is.EqualTo(DateTimeOffset.UnixEpoch.AddSeconds(10)));
        });
    }

    private static ProcessUsage Process(int pid, long token, ProcessLifetimeDomain domain) =>
        new(pid, token, "worker", 1) { LifetimeDomain = domain, ImagePath = "/apps/worker" };

    private static MonitorSample Sample(int second, IReadOnlyList<ProcessUsage> processes) =>
        new(DateTimeOffset.UnixEpoch.AddSeconds(second), 20, processes, 0) { IntervalSeconds = 1 };

    private static NetworkConnection Connection(int pid, long token, ProcessLifetimeDomain domain, int port) =>
        new(pid, token, TransportProtocol.Tcp, new IPEndPoint(IPAddress.Loopback, port))
            { LifetimeDomain = domain };

    private sealed class CountingProcesses(ProcessUsage[] processes) : IReadOnlyList<ProcessUsage>
    {
        internal int Visits { get; private set; }
        public int Count => processes.Length;
        public ProcessUsage this[int index] => processes[index];
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public IEnumerator<ProcessUsage> GetEnumerator()
        {
            foreach (var process in processes)
            {
                Visits++;
                yield return process;
            }
        }
    }
}
