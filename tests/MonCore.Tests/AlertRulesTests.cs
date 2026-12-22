using System.Diagnostics;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

public sealed class AlertRulesTests
{
    private const ulong GiB = 1UL << 30;

    [Test]
    public void AppExitNeedsARunningProcessFirstAndTheFullDuration()
    {
        var rules = Rules(App("editor.exe"));

        Assert.That(Feed(rules, 0, 20, "other"), Is.Empty, "An app that never ran has not exited");
        Assert.That(Feed(rules, 20, 1, "other", "editor"), Is.Empty);
        Assert.That(Feed(rules, 21, 2, "other"), Is.Empty);
        Assert.That(Feed(rules, 23, 1, "other"), Is.EqualTo(new[] { 23 }));
        Assert.That(Feed(rules, 24, 200, "other"), Is.Empty, "One exit is one alert");
    }

    [Test]
    public void AQuickRestartDoesNotAlert()
    {
        var rules = Rules(App("editor"));
        Feed(rules, 0, 1, "editor");
        Assert.That(Feed(rules, 1, 2, "other"), Is.Empty);
        Assert.That(Feed(rules, 3, 1, "editor"), Is.Empty);
        Assert.That(Feed(rules, 4, 2, "other"), Is.Empty);
    }

    [Test]
    public void ARepeatedExitWaitsForTheCooldown()
    {
        var rules = Rules(App("editor"));
        Feed(rules, 0, 1, "editor");
        Assert.That(Feed(rules, 1, 3, "other"), Is.EqualTo(new[] { 3 }));
        Feed(rules, 4, 1, "editor");
        Assert.That(Feed(rules, 5, 100, "other"), Is.EqualTo(new[] { 63 }));
    }

    [Test]
    public void GapsAndUnreadableSamplesAreNotAnExit()
    {
        var rules = Rules(App("editor"));
        Feed(rules, 0, 1, "editor");
        for (var second = 1; second < 10; second++)
        {
            var empty = Sample(second);
            Assert.That(rules.Observe(second % 2 == 0 ? empty with { IsGap = true } : empty), Is.Empty);
        }

        Assert.That(rules.Observe(Sample(10, "other") with { TotalCpuPercent = null }), Is.Empty);
        Assert.That(rules.Observe(Sample(11, "other") with { ResourceOnly = true }), Is.Empty);
        Assert.That(rules.Observe(Sample(12, "other") with { CompactedProcesses = 1 }), Is.Empty);
        // Two valid seconds, a jump, then a full new run.
        Assert.That(Feed(rules, 13, 2, "other"), Is.Empty);
        Assert.That(Feed(rules, 100, 3, "other"), Is.EqualTo(new[] { 102 }));
    }

    [Test]
    public void APathRuleTreatsAnUnreadablePathAsUnknown()
    {
        var rules = Rules(App(@"C:\Tools\editor.exe"));
        var running = new ProcessUsage(5, 1, "editor", 0, 0, 0) { ImagePath = @"C:\Tools\editor.exe" };
        rules.Observe(Sample(0) with { Processes = [running] });
        for (var second = 1; second < 10; second++)
            Assert.That(rules.Observe(Sample(second) with { Processes = [running with { ImagePath = "" }] }), Is.Empty);
        var elsewhere = running with { ImagePath = @"D:\Other\editor.exe" };
        Assert.That(Enumerable.Range(10, 3).Sum(second =>
            rules.Observe(Sample(second) with { Processes = [elsewhere] }).Count), Is.EqualTo(1));
    }

    [Test]
    public void ServiceAlertNeedsRunningThenStopped()
    {
        var rules = Rules(new AlertSetting(AlertCondition.ServiceStopped, true, 3) { Target = "spooler" });
        var second = 0;
        Assert.That(FeedService(1, 10), Is.Zero, "Stopped from the start");
        Assert.That(FeedService(4, 1), Is.Zero);
        Assert.That(FeedService(3, 10), Is.Zero, "Stopping is not stopped");
        Assert.That(FeedService(null, 10), Is.Zero, "An unavailable list proves nothing");
        Assert.That(FeedService(1, 3), Is.EqualTo(1));
        Assert.That(FeedService(1, 200), Is.Zero);
        return;

        int FeedService(uint? state, int count)
        {
            var fired = 0;
            for (var i = 0; i < count; i++)
            {
                var sample = Sample(second++, "other");
                var frame = state is { } value
                    ? new ServiceFrame(sample, [new ServiceGroup("s",
                        [new ServiceObservation("Spooler", "Print Spooler", value, 0, 0)], null, [])])
                    : new ServiceFrame(sample, [], false);
                fired += rules.Observe(sample, frame).Count;
            }

            return fired;
        }
    }

    [Test]
    public void LowSpaceAlertsOnceUntilSpaceClearlyRecovers()
    {
        var rules = Rules(new AlertSetting(AlertCondition.PrimaryDiskSpace, true, 3) { FreeGiB = 10 });
        var second = 0;
        Assert.That(FeedSpace(10 * GiB, 5), Is.Zero, "At the limit is not below it");
        Assert.That(FeedSpace(null, 5), Is.Zero);
        Assert.That(FeedSpace(9 * GiB, 3), Is.EqualTo(1));
        Assert.That(FeedSpace(9 * GiB, 300), Is.Zero);
        Assert.That(FeedSpace(10 * GiB + GiB / 2, 10), Is.Zero);
        Assert.That(FeedSpace(9 * GiB, 10), Is.Zero, "Hovering near the limit does not repeat");
        Assert.That(FeedSpace(12 * GiB, 3), Is.Zero);
        Assert.That(FeedSpace(9 * GiB, 3), Is.EqualTo(1));
        Assert.That(FeedSpace(9 * GiB, 3, "D:"), Is.EqualTo(1), "A newly chosen drive starts afresh");
        return;

        int FeedSpace(ulong? free, int count, string drive = "C:")
        {
            return Enumerable.Range(0, count).Sum(_ => rules.Observe(Sample(second++, "other") with
            {
                Resources = new ResourceSample { DiskName = drive, DiskFreeBytes = free }
            }).Count);
        }
    }

    [Test]
    public void NormalizingKeepsBothDrivesAndDropsInvalidTargets()
    {
        var app = App("editor.exe");
        var normalized = AlertSetting.NormalizeAlerts([
            null, app, app with { Target = "EDITOR.EXE" }, app with { Target = " " }, app with { Target = null! },
            new AlertSetting(AlertCondition.SecondaryDiskSpace, true, 900) { FreeGiB = double.NaN, Target = "x" },
            .. Enumerable.Range(0, 20).Select(i =>
                new AlertSetting(AlertCondition.ServiceStopped, true, 5) { Target = "service" + i })
        ]);

        Assert.That(normalized.Take(3), Is.EqualTo(new[]
        {
            AlertSetting.Defaults[0], new AlertSetting(AlertCondition.SecondaryDiskSpace, true, 300), app
        }));
        Assert.That(normalized, Has.Length.EqualTo(3 + AlertSetting.MaxTargetsPerCondition));
        Assert.That(AlertSetting.NormalizeAlerts(null), Is.EqualTo(AlertSetting.Defaults));
    }

    private static AlertSetting App(string target) =>
        new(AlertCondition.ApplicationExited, true, 3) { Target = target };

    private static AlertRules Rules(AlertSetting alert) => new([alert], TimeSpan.FromMinutes(1));

    /// <summary>Feed identical samples one second apart and return the seconds at which an alert fired.</summary>
    private static int[] Feed(AlertRules rules, int start, int count, params string[] names)
    {
        return Enumerable.Range(start, count).Where(second => rules.Observe(Sample(second, names)).Count > 0).ToArray();
    }

    private static MonitorSample Sample(int second, params string[] names)
    {
        return new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(second), 1,
            names.Select((name, index) => new ProcessUsage(index + 1, 1, name, 0, 0, 0)).ToArray(), 0,
            MonotonicTimestamp: (1000L + second) * Stopwatch.Frequency);
    }
}
