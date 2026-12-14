using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

public sealed class BackgroundCollectionReadinessTests
{
    [TestCase("install", true)]
    [TestCase("enable", true)]
    [TestCase("disable", false)]
    [TestCase("clear", false)]
    [TestCase("remove-and-clear", false)]
    public async Task InstallAndEnableCheckForReadiness(string operation, bool shouldVerify)
    {
        var verified = false;
        await BackgroundCollectionController.VerificationFor(operation,
            _ => { verified = true; return Task.CompletedTask; })(CancellationToken.None);
        Assert.That(verified, Is.EqualTo(shouldVerify));
    }

    [TestCase(true, true, true, false, false, false, false)]
    [TestCase(false, false, true, false, false, false, false)]
    [TestCase(false, true, false, false, false, true, false)]
    [TestCase(false, true, true, true, false, true, false)]
    [TestCase(false, true, true, false, false, true, true)]
    [TestCase(false, true, true, false, true, true, true)]
    public async Task RestartUpgradeRequiresAnEligibleUpdateAndAnOpenWindow(bool diagnostic, bool expectedRestart,
        bool updateNeeded, bool closing, bool installFails, bool checkedUpdate, bool installed)
    {
        var checkedActual = false;
        var installedActual = false;
        await BackgroundCollectionController.RefreshAfterUpdateAsync(diagnostic, () => expectedRestart,
            _ => { checkedActual = true; return Task.FromResult(updateNeeded); }, () => closing, _ =>
            {
                installedActual = true;
                return installFails ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask;
            }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(checkedActual, Is.EqualTo(checkedUpdate));
            Assert.That(installedActual, Is.EqualTo(installed));
        });
    }

    [TestCase(false, true, 0, false, true, false, false)]
    [TestCase(true, false, 0, false, true, false, false)]
    [TestCase(true, true, 0, true, true, false, false)]
    [TestCase(true, true, -1, false, true, false, false)]
    [TestCase(true, true, 10, false, true, false, false)]
    [TestCase(true, true, 9, false, false, true, false)]
    [TestCase(true, true, 0, false, true, true, true)]
    public void ReadinessRequiresAStartedServiceFreshHealthyReadingAndCheckpoint(bool running, bool hasHealth,
        int ageSeconds, bool failed, bool hasArchive, bool readsArchive, bool expected)
    {
        var now = DateTimeOffset.UnixEpoch;
        var checkedArchive = false;
        var trusted = BackgroundCollectionController.HasFreshArchive(new(true, true, running, false, false),
            hasHealth ? (now.AddSeconds(-ageSeconds), failed) : null, now,
            () => { checkedArchive = true; return hasArchive; });
        Assert.Multiple(() =>
        {
            Assert.That(trusted, Is.EqualTo(expected));
            Assert.That(checkedArchive, Is.EqualTo(readsArchive));
        });
    }

    [Test]
    public async Task WaitStopsAtFirstReadyProbeWithoutWaitingAgain()
    {
        var clock = new Clock();
        var probes = 0;
        var waits = 0;
        await BackgroundCollectionController.WaitForFreshCollectionAsync(_ => Task.FromResult(++probes == 3),
            clock, _ => { waits++; clock.Advance(1); return Task.CompletedTask; }, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(probes, Is.EqualTo(3));
            Assert.That(waits, Is.EqualTo(2));
        });
    }

    [Test]
    public void WaitStopsProbingAtTheDeadline()
    {
        var clock = new Clock();
        var probes = 0;
        Assert.That(async () => await BackgroundCollectionController.WaitForFreshCollectionAsync(
                _ => { probes++; return Task.FromResult(false); }, clock,
                _ => { clock.Advance(5); return Task.CompletedTask; }, CancellationToken.None),
            Throws.TypeOf<TimeoutException>());
        Assert.That(probes, Is.EqualTo(4));
    }

    [Test]
    public void WaitPropagatesTheOriginalCancellation()
    {
        using var source = new CancellationTokenSource();
        var failure = Assert.CatchAsync<OperationCanceledException>(async () =>
            await BackgroundCollectionController.WaitForFreshCollectionAsync(_ => Task.FromResult(false),
                new Clock(), token =>
                {
                    source.Cancel();
                    return Task.FromCanceled(token);
                }, source.Token));
        Assert.That(failure!.CancellationToken, Is.EqualTo(source.Token));
    }

    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        internal void Advance(int seconds) => _ticks += TimeSpan.FromSeconds(seconds).Ticks;
    }
}
