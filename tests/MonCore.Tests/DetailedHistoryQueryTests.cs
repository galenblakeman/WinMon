using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

public sealed class DetailedHistoryQueryTests
{
    private static readonly DateTimeOffset Peak = new(2026, 12, 22, 14, 19, 8, TimeSpan.Zero);

    [Test]
    public void ExactIntervalReturnsOnlyObservationsInsideItsHalfOpenBounds()
    {
        MonitorSample[] samples =
        [
            new(Peak.AddMilliseconds(-1), 99, [], 0),
            new(Peak.AddMilliseconds(250), 90.4296875, [new(22096, 1234, "vmmem", 71.240234375)], 0),
            new(Peak.AddSeconds(1), 100, [], 0)
        ];

        var page = DetailedHistoryQuery.Read(samples, Peak, Peak.AddSeconds(1));

        Assert.Multiple(() =>
        {
            Assert.That(page.MatchingObservations, Is.EqualTo(1));
            Assert.That(page.Observations.Single().Timestamp, Is.EqualTo(Peak.AddMilliseconds(250)));
            Assert.That(page.Observations.Single().Processes.Single().ProcessId, Is.EqualTo(22096));
            Assert.That(page.RetainedStartUtc, Is.EqualTo(samples[0].Timestamp));
            Assert.That(page.RetainedEndUtc, Is.EqualTo(samples[^1].Timestamp));
            Assert.That(page.NextOffset, Is.Null);
        });
    }

    [Test]
    public void PagingIsBoundedAndReportsTheNextMatchingOffset()
    {
        var samples = Enumerable.Range(0, 35)
            .Select(second => new MonitorSample(Peak.AddSeconds(second), second, [], 0)).ToArray();

        var page = DetailedHistoryQuery.Read(samples, Peak, Peak.AddMinutes(1), offset: 10, limit: 20);

        Assert.That(page.Observations, Has.Count.EqualTo(20));
        Assert.That(page.Observations[0].Timestamp, Is.EqualTo(Peak.AddSeconds(10)));
        Assert.That(page.NextOffset, Is.EqualTo(30));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DetailedHistoryQuery.Read(samples, Peak, Peak.AddMinutes(1), limit: DetailedHistoryQuery.MaximumLimit + 1));
    }
}
