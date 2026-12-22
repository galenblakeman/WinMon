using System.ComponentModel;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class ReliabilityEventReaderTests
{
    [Test]
    public void EachLogKeepsItsOwnCoverageAndOldestRecord()
    {
        var origin = DateTimeOffset.UnixEpoch;
        var queries = new List<string>();
        var reader = new WindowsHistoryEventReader((query, _, _, _, _, newestFirst) =>
        {
            queries.Add(query);
            if (query.Contains("\"Application\"", StringComparison.Ordinal)) throw new Win32Exception(5);
            return newestFirst
                ? [new IncidentEvent(origin.AddDays(3), "disk", 7, IncidentEventLevel.Error, "Bad block")]
                : [new IncidentEvent(origin.AddDays(2), "Other", 1, IncidentEventLevel.Information, "")];
        });

        var result = reader.ReadReliability(origin, origin.AddDays(7), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Application.Coverage.Status, Is.EqualTo(IncidentEventCoverageStatus.Unreadable));
            Assert.That(result.Application.Events, Is.Empty);
            Assert.That(result.System.Coverage,
                Is.EqualTo(new IncidentEventLogCoverage("System", IncidentEventCoverageStatus.Complete)));
            Assert.That(result.System.Events.Single().Message, Is.EqualTo("Bad block"));
            Assert.That(result.System.OldestRetainedEvent, Is.EqualTo(origin.AddDays(2)));
            var system = queries.Single(query => query.Contains("6008", StringComparison.Ordinal));
            Assert.That(system, Does.Contain("EventID=129").And.Not.Contain("WindowsUpdateClient")
                .And.Not.Contain("7034"));
        });
    }

    [Test]
    [NUnit.Framework.Category("Integration")]
    public void RealLogsReportHowFarBackTheyReach()
    {
        var end = DateTimeOffset.UtcNow;
        var result = new WindowsHistoryEventReader().ReadReliability(end.AddDays(-30), end, CancellationToken.None);

        foreach (var log in new[] { result.Application, result.System })
        {
            Assert.That(log.Coverage.Status, Is.EqualTo(IncidentEventCoverageStatus.Complete), log.Coverage.Log);
            Assert.That(log.OldestRetainedEvent, Is.Not.Null, log.Coverage.Log);
        }

        TestContext.Out.WriteLine(string.Join(", ", ReliabilityHistory
            .Build(result.Application.Events.Concat(result.System.Events), end.AddDays(-30), end)
            .GroupBy(entry => entry.Kind).Select(group => $"{group.Key}={group.Count()}")));
        TestContext.Out.WriteLine($"{result.Application.OldestRetainedEvent:O} {result.System.OldestRetainedEvent:O}");
    }
}
