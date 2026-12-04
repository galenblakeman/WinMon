using System.Net;
using System.Net.NetworkInformation;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

/// <summary>History retains every frame, so unchanged rows must stay the same objects from tick to tick.</summary>
[TestFixture]
public sealed class ConnectionRowReuseTests
{
    [Test]
    public void AnUnchangedTableReturnsThePreviousListAndRows()
    {
        var reuse = new WindowsConnections.RowReuse();
        var first = reuse.Apply([Row(1, 50_000), Row(2, 50_001)]);
        var second = reuse.Apply([Row(1, 50_000), Row(2, 50_001)]);
        Assert.That(second, Is.SameAs(first));
    }

    [Test]
    public void AChangedTableKeepsUnchangedRowObjectsInItsNewList()
    {
        var reuse = new WindowsConnections.RowReuse();
        var first = reuse.Apply([Row(1, 50_000), Row(2, 50_001)]);
        var second = reuse.Apply([Row(2, 50_001), Row(3, 50_002)]);
        Assert.Multiple(() =>
        {
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(second[0], Is.SameAs(first[1]));
            Assert.That(second[1], Is.EqualTo(Row(3, 50_002)));
            Assert.That(first, Is.EqualTo(new[] { Row(1, 50_000), Row(2, 50_001) }),
                "Retained frames must not change.");
        });
    }

    [Test]
    public void AnyFieldDifferenceProducesANewRow()
    {
        var reuse = new WindowsConnections.RowReuse();
        var first = reuse.Apply([Row(1, 50_000)]);
        var changes = new[]
        {
            Row(1, 50_000) with { ProcessCreationTicks = 99 },
            Row(1, 50_000) with { State = TcpState.CloseWait },
            Row(1, 50_000) with { RemoteEndpoint = new IPEndPoint(IPAddress.Parse("203.0.113.9"), 443) }
        };
        foreach (var changed in changes)
        {
            var next = new WindowsConnections.RowReuse();
            next.Apply([first[0]]);
            Assert.That(next.Apply([changed])[0], Is.SameAs(changed).And.Not.SameAs(first[0]));
        }
    }

    [Test]
    public void ReorderedRowsReturnANewListInTheNewOrder()
    {
        var reuse = new WindowsConnections.RowReuse();
        var first = reuse.Apply([Row(1, 50_000), Row(2, 50_001)]);
        var second = reuse.Apply([Row(2, 50_001), Row(1, 50_000)]);
        Assert.Multiple(() =>
        {
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(second[0], Is.SameAs(first[1]));
            Assert.That(second[1], Is.SameAs(first[0]));
        });
    }

    private static NetworkConnection Row(int processId, int port)
    {
        return new NetworkConnection(processId, 1000 + processId,
            TransportProtocol.Tcp, new IPEndPoint(IPAddress.Loopback, port),
            new IPEndPoint(IPAddress.Parse("203.0.113.24"), 443), TcpState.Established);
    }
}