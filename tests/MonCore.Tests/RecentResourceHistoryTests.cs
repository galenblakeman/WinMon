using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

public sealed class RecentResourceHistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly RestartClock Clock = new(() => 100_000_000, () => 100_000, 1000);
    private static MonitorSample Sample(int seconds, bool resourceOnly = false, double interval = 2) =>
        new(Now.AddSeconds(seconds), resourceOnly ? 25 : 75, [], 0, false, 100_000_000 + seconds * 1000)
        { IntervalSeconds = interval, ResourceOnly = resourceOnly };

    [Test]
    public void MergeFillsClosedPeriodsAndPreservesDesktopKeysAndOverlappingIntervals()
    {
        var desktop = new[] { Sample(-8, interval: 1), Sample(-7, interval: 1), Sample(-2) };
        var machine = new[] { Sample(-12, true), Sample(-10, true), Sample(-8, true), Sample(-6, true), Sample(-4, true), Sample(-2, true) };
        var merged = RecentResourceHistory.Merge(desktop, machine, Clock, Now, 600);
        Assert.Multiple(() =>
        {
            Assert.That(merged.Samples.Select(s => (s.Timestamp - Now).TotalSeconds),
                Is.EqualTo(new[] { -12d, -10, -8, -7, -4, -2 }));
            Assert.That(merged.Samples.Where(s => !s.ResourceOnly), Is.EqualTo(desktop));
            Assert.That(merged.Samples.Select(s => s.MonotonicTimestamp), Is.Ordered.Ascending);
            Assert.That(merged.Samples.Where(s => s.ResourceOnly).All(s => s.Processes.Count == 0), Is.True);
        });
    }

    [Test]
    public void MergeFiltersExpiredAndFutureSamplesAndKeepsUnavailablePeriodsAsGaps()
    {
        var machine = new[] { Sample(-601, true), Sample(-20, true), Sample(-2, true), Sample(1, true) };
        var merged = RecentResourceHistory.Merge([], machine, Clock, Now, 600);
        Assert.Multiple(() =>
        {
            Assert.That(merged.Samples.Select(s => s.Timestamp), Is.EqualTo(new[] { Now.AddSeconds(-20), Now.AddSeconds(-2) }));
            Assert.That(merged.Samples.All(s => s.IsGap && s.IntervalSeconds == 0), Is.True);
        });
    }

    [Test]
    public void EarlyBootBackfillUsesPositiveClockAndDoesNotFeedUsageOrLiveSubscribers()
    {
        var earlyBoot = new RestartClock(() => 5000, () => 5000, 1000);
        var merged = RecentResourceHistory.Merge([], [Sample(-20, true), Sample(-18, true)], earlyBoot, Now, 600);
        var session = new MonitorSession(() => throw new InvalidOperationException(), () => new(), action => action());
        session.LiveSampleRecorded += _ => Assert.Fail("Restored observations are not live samples.");
        session.ReplaceRestoredHistory(merged.Samples, merged.LiveOffset);
        Assert.Multiple(() =>
        {
            Assert.That(session.History.Samples, Has.Count.EqualTo(2));
            Assert.That(session.History.Latest!.MonotonicTimestamp, Is.GreaterThan(0));
            Assert.That(session.HistoryClockOffset, Is.GreaterThan(0));
            Assert.That(UsageLedger.IsValid(session.History.Latest), Is.False);
            Assert.That(IncidentTimeline.Changes(session.History.Samples[0], session.History.Samples[1]), Is.Null);
        });
    }

    [Test]
    public void ClockCorrectionKeepsDesktopRecordingWithoutGuessingAMachineJoin()
    {
        var desktop = new[] { Sample(-20), Sample(-30) with { MonotonicTimestamp = 100_000_000 - 18_000 } };
        var merged = RecentResourceHistory.Merge(desktop, [Sample(-10, true)], Clock, Now, 600);
        Assert.That(merged.Samples, Is.EqualTo(desktop));
    }

    [Test]
    public void MergeSharesTheDesktopRebootOffsetAndPreservesItsInvestigationKey()
    {
        var earlyBoot = new RestartClock(() => 5000, () => 5000, 1000);
        var desktop = Sample(-2) with { MonotonicTimestamp = 599000 };
        var merged = RecentResourceHistory.Merge([desktop], [Sample(-6, true), Sample(-4, true)],
            earlyBoot, Now, 600, desktopLiveOffset: 596000);
        Assert.Multiple(() =>
        {
            Assert.That(merged.Samples[^1], Is.SameAs(desktop));
            Assert.That(merged.Samples.Select(s => s.MonotonicTimestamp), Is.EqualTo(new[] { 595000L, 597000, 599000 }));
            Assert.That(merged.LiveOffset, Is.EqualTo(596000));
        });
    }

    [Test]
    public void FirstDesktopObservationAfterAClosedPeriodGapKeepsItsKeyButBreaksTheChart()
    {
        var desktop = Sample(-2);
        var merged = RecentResourceHistory.Merge([desktop], [Sample(-30, true), Sample(-28, true)], Clock, Now, 600);
        Assert.Multiple(() =>
        {
            Assert.That(merged.Samples[^1].IsGap, Is.True);
            Assert.That(merged.Samples[^1].IntervalSeconds, Is.Zero);
            Assert.That(SampleKey.Of(merged.Samples[^1]), Is.EqualTo(SampleKey.Of(desktop)));
        });
    }

    [Test]
    public void CatchupReplacesTheDesktopWarmupGapWithObservedServiceReadingsWithoutReplayingLiveState()
    {
        var session = new MonitorSession(() => throw new InvalidOperationException(), () => new(), action => action());
        var older = Sample(-12, true);
        session.Record(older);
        session.Record(Sample(-10, true));
        var baseline = Sample(-2) with { IsGap = true, IntervalSeconds = 0, TotalCpuPercent = null };
        session.Record(baseline);
        var live = Sample(-1, interval: 1) with { IntervalCpuTicks = 1000 };
        session.Record(live, live);
        var usage = System.Text.Json.JsonSerializer.Serialize(session.Usage.Export());
        session.LiveSampleRecorded += _ => Assert.Fail("Catch-up must not publish historical observations as live.");
        session.Recorded += () => Assert.Fail("Catch-up must not impersonate a sampling drain.");

        var imported = session.BackfillResourceHistory(
            [Sample(-8, true), Sample(-6, true), Sample(-4, true), Sample(-2, true), Sample(1, true)], Clock, Now);

        Assert.Multiple(() =>
        {
            Assert.That(imported, Is.EqualTo(4));
            Assert.That(session.History.Samples.Select(s => (s.Timestamp - Now).TotalSeconds),
                Is.EqualTo(new[] { -12d, -10, -8, -6, -4, -2, -1 }));
            Assert.That(session.History.Samples.Any(s => s.IsGap), Is.False);
            Assert.That(session.History.Samples[0], Is.SameAs(older));
            Assert.That(session.Latest, Is.SameAs(live));
            Assert.That(session.LatestFull, Is.SameAs(live));
            Assert.That(session.HistoryClockOffset, Is.Zero);
            Assert.That(System.Text.Json.JsonSerializer.Serialize(session.Usage.Export()), Is.EqualTo(usage));
        });
    }

    [Test]
    public void CatchupKeepsRealServiceGapsAndDoesNotChangeClosedSessions()
    {
        var baseline = Sample(-6) with { IsGap = true, IntervalSeconds = 0 };
        var machineGap = Sample(-6, true) with { IsGap = true, IntervalSeconds = 0 };
        var merged = RecentResourceHistory.Merge([baseline, Sample(-1, interval: 1)],
            [Sample(-8, true), machineGap, Sample(-4, true)], Clock, Now, 600);
        Assert.That(merged.Samples.Any(s => s.IsGap && s.Timestamp == machineGap.Timestamp), Is.True);

        var session = new MonitorSession(() => throw new InvalidOperationException(), () => new(), action => action());
        session.Record(Sample(-1));
        session.Close();
        Assert.That(session.BackfillResourceHistory([Sample(-2, true)], Clock, Now), Is.Zero);
        Assert.That(session.History.Samples, Has.Count.EqualTo(1));
    }
}
