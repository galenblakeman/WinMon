using MonCore.Monitoring;
using NUnit.Framework;

namespace WinMon.Mcp.Tests;

public sealed class IncidentResponseTrimCoverageTests
{
    private static readonly DateTimeOffset Timestamp = DateTimeOffset.UnixEpoch;

    [Test]
    public void MultiplePointsKeepTheFirstHalfBeforeTrimmingEvents()
    {
        var source = Bundle([Point(0), Point(1), Point(2), Point(3)], [Event()]);
        var (data, count) = Responses.TrimIncident(source);
        Assert.Multiple(() =>
        {
            Assert.That(data.Points.Select(point => point.Index), Is.EqualTo(new[] { 0, 1 }));
            Assert.That(data.Events, Is.SameAs(source.Events));
            Assert.That(count, Is.EqualTo(2));
        });
    }

    [Test]
    public void OnePointTrimsEventsBeforeRemovingPointDetail()
    {
        var source = Bundle([Point(0)], [Event(), Event()]);
        var (data, count) = Responses.TrimIncident(source);
        Assert.Multiple(() =>
        {
            Assert.That(data.Points, Is.SameAs(source.Points));
            Assert.That(data.Events, Has.Length.EqualTo(1));
            Assert.That(count, Is.EqualTo(1));
        });
    }

    [Test]
    public void OneOversizedPointDropsDetailsAndRetainsNullVersusEmptyCollections()
    {
        var point = Point(0) with
        {
            Processes = [new IncidentRankedProcess(default!, 1)],
            Started = [], Stopped = null, Traffic = [], MoreProcesses = false
        };
        var (data, count) = Responses.TrimIncident(Bundle([point], []));
        Assert.Multiple(() =>
        {
            Assert.That(data.Points, Has.Length.EqualTo(1));
            Assert.That(data.Points[0].Processes, Is.Empty);
            Assert.That(data.Points[0].Started, Is.Empty);
            Assert.That(data.Points[0].Stopped, Is.Null);
            Assert.That(data.Points[0].Traffic, Is.Empty);
            Assert.That(data.Points[0].MoreProcesses, Is.True);
            Assert.That(count, Is.EqualTo(1));
        });
    }

    [Test]
    public void DetailedHistoryTrimmingKeepsPaginationAlignedWithRetainedPoints()
    {
        var history = new DetailedHistoryResult(Timestamp, Timestamp, Timestamp, Timestamp,
            3, 5, [Point(0), Point(1), Point(2)], null);
        var (data, count) = Responses.TrimDiagnosticData(history);
        Assert.That(data, Is.TypeOf<DetailedHistoryResult>());
        var trimmed = (DetailedHistoryResult)data!;
        Assert.Multiple(() =>
        {
            Assert.That(trimmed.Points.Select(point => point.Index), Is.EqualTo(new[] { 0 }));
            Assert.That(trimmed.NextOffset, Is.EqualTo(6));
            Assert.That(count, Is.EqualTo(1));
        });
    }

    private static IncidentBundleResult Bundle(IncidentPoint[] points, SavedIncidentEvent[] events) =>
        new(1, "Cpu", points.Length, Timestamp, Timestamp, 0, Timestamp, 0, points,
            [], false, events.Length, 0, events);

    private static IncidentPoint Point(int index) =>
        new(index, Timestamp, 1, false, 0, 0, 1,
            SystemMetrics.From(new MonitorSample(Timestamp, 1, [], 0)),
            null, null, null, null, [], false, null, null, null, null, null, null, null);

    private static SavedIncidentEvent Event() =>
        new(Timestamp, "provider", 1, "Error", null, false, null);
}
