using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

public sealed class NetworkAdapterTotalsTests
{
    [TestCase(400L, 1100L)]
    [TestCase(1100L, 400L)]
    public void CounterDropAboveInitialBaselineStartsANewSessionTotal(long received, long sent)
    {
        var start = new WindowsResourceSampler.NetworkObservation("adapter", 1000, 1, 100, 100);
        var prior = start with { Timestamp = 2, Received = 1000, Sent = 1000 };
        var current = prior with { Timestamp = 3, Received = received, Sent = sent };

        var reset = WindowsResourceSampler.NetworkTotals(start, current, prior);
        var next = current with { Timestamp = 4, Received = received + 20, Sent = sent + 30 };
        var continued = WindowsResourceSampler.NetworkTotals(reset.Start, next, current);

        Assert.Multiple(() =>
        {
            Assert.That(reset.Start, Is.EqualTo(current));
            Assert.That((reset.Received, reset.Sent), Is.EqualTo((0UL, 0UL)));
            Assert.That((continued.Received, continued.Sent), Is.EqualTo((20UL, 30UL)));
            Assert.That(WindowsResourceSampler.NetworkRate(prior, current, true), Is.Null);
            Assert.That(WindowsResourceSampler.NetworkRate(prior, current, false), Is.Null);
        });
    }
}
