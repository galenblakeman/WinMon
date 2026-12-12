using System.IO;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class BackgroundTrendReaderTests
{
    [Test]
    public void MachineHistoryReadingIsAvailableWithoutASetupBundleOnlyOutsideTheStore()
    {
#if WINMON_STORE
        Assert.That(BackgroundTrendReader.Supported, Is.False);
#else
        Assert.That(BackgroundTrendReader.Supported, Is.True);
#endif
    }
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    [TestCase(false, true, true, true, true, null)]
    [TestCase(true, false, true, true, true, null)]
    [TestCase(true, true, true, true, false, true)]
    [TestCase(true, true, false, false, true, false)]
    [TestCase(true, true, false, false, false, null)]
    public async Task SourcePickerRequiresAServiceOrAnArchiveAndDefaultsToTheEnabledState(bool available,
        bool current, bool serviceExists, bool enabled, bool archiveExists, bool? machineDefault)
    {
        bool? actual = null;
        var reads = 0;
        var files = 0;
        await BackgroundTrendReader.ConfigureSourceAsync(() => available, () =>
        {
            reads++;
            return Task.FromResult(new BackgroundCollectionController.State(serviceExists, enabled, false, false, false));
        }, () => current, () => { files++; return archiveExists; }, selected => actual = selected);
        Assert.Multiple(() =>
        {
            Assert.That(reads, Is.EqualTo(available ? 1 : 0));
            Assert.That(files, Is.EqualTo(available && current && !serviceExists ? 1 : 0));
            Assert.That(actual, Is.EqualTo(machineDefault));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task PublishesARangeEndingNowWithTheCommittedTimestampOnlyWhenThereAreReadings(bool populated)
    {
        var archive = new ResourceTrendArchive();
        var committed = Now.AddMinutes(-1);
        if (populated) archive.Add(new MonitorSample(committed, 42, [], 0) { IntervalSeconds = 2 });
        var clock = new FixedClock();
        ResourceTrendArchiveState? received = null;
        string? notice = null;
        await BackgroundTrendReader.RefreshAsync(_ => Task.FromResult(archive), clock, () => true,
            (snapshot, message) => (received, notice) = (snapshot, message), CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(received!.EndUtc, Is.EqualTo(Now));
            Assert.That(received.Buckets.Length > 0, Is.EqualTo(populated));
            Assert.That(notice, Is.EqualTo(populated
                ? Strings.Format(Strings.BackgroundCollectionSnapshot, committed.ToLocalTime().ToString("g")) : null));
        });
    }

    [Test]
    public async Task ReadFailureIsReportedOnlyToTheCurrentHistoryWindow()
    {
        Func<CancellationToken, Task<ResourceTrendArchive>> fail = _ =>
            Task.FromException<ResourceTrendArchive>(new IOException("archive unavailable"));
        var clock = new FixedClock();
        await BackgroundTrendReader.RefreshAsync(fail, clock, () => false,
            (_, _) => Assert.Fail("A stale result must not reach the old window."), CancellationToken.None);
        string? notice = null;
        await BackgroundTrendReader.RefreshAsync(fail, clock, () => true, (snapshot, message) =>
        {
            Assert.That(snapshot, Is.Null);
            notice = message;
        }, CancellationToken.None);
        Assert.That(notice, Is.EqualTo(Strings.ResourceTrendsLoadError));
    }

    [Test]
    public async Task CancellationLeavesTheExistingSnapshotAlone()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        await BackgroundTrendReader.RefreshAsync(Task.FromCanceled<ResourceTrendArchive>, new FixedClock(),
            () => throw new AssertionException("Cancellation must not check publish eligibility."),
            (_, _) => Assert.Fail("Cancellation must not replace history."), source.Token);
    }

    [TestCase(1, 2, true, true, false)]
    [TestCase(2, 2, false, true, false)]
    [TestCase(2, 2, true, false, false)]
    [TestCase(2, 2, true, true, true)]
    public void PublishGuardRejectsOlderRequestsAndWindowsThatNoLongerShowMachineTrends(long request,
        long latest, bool recorder, bool machine, bool expected)
    {
        Assert.That(BackgroundTrendReader.IsCurrent(request, latest, recorder, () => machine), Is.EqualTo(expected));
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
