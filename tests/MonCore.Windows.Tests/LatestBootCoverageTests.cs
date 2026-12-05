using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

public sealed class LatestBootCoverageTests
{
    [Test]
    [Category("Integration")]
    public void LatestBootReadingReturnsAValidRecordWhenTheChannelHasOne()
    {
        var boot = new WindowsHistoryEventReader().ReadLatestBoot(CancellationToken.None);
        if (boot is null) return;

        Assert.Multiple(() =>
        {
            Assert.That(boot.Value.Timestamp, Is.LessThanOrEqualTo(DateTimeOffset.UtcNow));
            Assert.That(boot.Value.Duration, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(boot.Value.Duration, Is.LessThanOrEqualTo(TimeSpan.FromDays(1)));
        });
    }

    [Test]
    [Category("Integration")]
    public void LatestBootReadingHonorsACanceledToken()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.That(() => new WindowsHistoryEventReader().ReadLatestBoot(cancellation.Token),
            Throws.InstanceOf<OperationCanceledException>());
    }
}
