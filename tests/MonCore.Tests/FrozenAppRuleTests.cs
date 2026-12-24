using System.Diagnostics;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
public sealed class FrozenAppRuleTests
{
    private static readonly DateTimeOffset Anchor = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void FiresOnceForAFreezeAndNamesTheAppFromItsFirstFrozenSample()
    {
        var fired = Feed(Rules(3), "..xxxxxx");

        var (second, capture) = fired.Single();
        Assert.Multiple(() =>
        {
            Assert.That(second, Is.EqualTo(4));
            Assert.That(capture.Process!.Name, Is.EqualTo("editor"));
            Assert.That(capture.Peak.Timestamp, Is.EqualTo(Anchor.AddSeconds(2)));
        });
    }

    [TestCase("xx.xx.xx", Description = "Recovery restarts the count")]
    [TestCase("xx?xx?xx", Description = "An unreadable window list restarts the count")]
    [TestCase("xx-xx-xx", Description = "A sampling gap restarts the count")]
    public void BrokenRunsDoNotFire(string states)
    {
        Assert.That(Feed(Rules(3), states), Is.Empty);
    }

    [Test]
    public void FiresAgainOnlyAfterTheAppRespondsForTheSameDuration()
    {
        Assert.That(Feed(Rules(3), "xxxx..xxxx").Select(f => f.Second), Is.EqualTo(new[] { 2 }));
        Assert.That(Feed(Rules(3), "xxxx...xxxx").Select(f => f.Second), Is.EqualTo(new[] { 2, 9 }));
    }

    [Test]
    public void EachAppHasItsOwnRunAndAReusedPidStartsAfresh()
    {
        var rules = Rules(3);
        var fired = new List<string>();
        for (var second = 0; second < 4; second++)
            fired.AddRange(rules.Observe(Sample(second,
                    App(1, second < 2 ? 10 : 20, "reused", true), App(2, 10, "stuck", true)))
                .Select(capture => capture.Process!.Name + second));

        Assert.That(fired, Is.EqualTo(new[] { "stuck2" }));
    }

    [Test]
    public void AProcessCpuRuleAndTheFrozenAppRuleKeepSeparateRuns()
    {
        var rules = new CaptureRules([new(CaptureMetric.Process, true, 50, 3), Rule(3)], TimeSpan.Zero, 1);
        var fired = Enumerable.Range(0, 3)
            .SelectMany(second => rules.Observe(Sample(second, App(1, 10, "editor", true) with { CpuPercent = 90 })))
            .Select(capture => capture.Rule.Metric);

        Assert.That(fired, Is.EqualTo(new[] { CaptureMetric.Process, CaptureMetric.AppNotResponding }));
    }

    [Test]
    public void AnAppTheUserSuspendedIsNotFrozen()
    {
        var suspended = true;
        var rules = new CaptureRules([Rule(2)], TimeSpan.Zero, 1, paused: _ => suspended);

        Assert.That(Feed(rules, "xxxx"), Is.Empty);
        suspended = false;
        Assert.That(Feed(rules, "xx", 4), Has.Count.EqualTo(1));
    }

    [Test]
    public void StoredSettingsKeepOnlyTheSwitchesAndDuration()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CaptureRuleSetting.NormalizeNotResponding(null), Is.EqualTo(CaptureRuleSetting.NotResponding));
            Assert.That(
                CaptureRuleSetting.NormalizeNotResponding(new CaptureRuleSetting(CaptureMetric.Cpu, true, double.NaN, 900)
                    { Target = "x", AlertOnly = true }),
                Is.EqualTo(new CaptureRuleSetting(CaptureMetric.AppNotResponding, true, 1, 300) { AlertOnly = true }));
            Assert.That(CaptureRuleSetting.Defaults.Select(rule => rule.Metric),
                Does.Not.Contain(CaptureMetric.AppNotResponding),
                "An older WinMon rejects a rule list with a metric it does not know.");
        });
    }

    [Test]
    public void AGroupIsFrozenWhileAnyCurrentMemberIs()
    {
        var busy = App(1, 10, "editor", false) with { ImagePath = @"C:\editor.exe", CpuPercent = 10 };
        var frozen = App(2, 10, "editor", true) with { ImagePath = @"C:\editor.exe", CpuPercent = 1 };

        Assert.That(Group(Sample(1, busy, frozen)), Is.True);
        Assert.That(Group(Sample(1, busy, frozen), Sample(2, busy)), Is.False);

        static bool Group(params MonitorSample[] samples) =>
            ProcessRanking.Rank(samples, grouped: true).Processes.Single().NotResponding;
    }

    [Test]
    public void ProcessJsonNamesTheStateOnlyWhenFrozen()
    {
        Assert.That(JsonSerializer.Serialize(App(1, 10, "editor", false)), Does.Not.Contain("NotResponding"));
        var json = JsonSerializer.Serialize(App(1, 10, "editor", true));
        Assert.That(JsonSerializer.Deserialize<ProcessUsage>(json)!.NotResponding, Is.True);
    }

    [Test]
    [Category("Integration")]
    public void ACollectorSavesTheTriggerWithTheCpuTimeline()
    {
        var collector = new IncidentCollector(Rule(2), true, 60);
        for (var second = 0; second < 20; second++)
        {
            var sample = Sample(second, App(1, 10, "editor", second >= 2));
            if (collector.Observe(sample, sample, null, null)) break;
        }

        var recording = collector.CreateRecording()!;
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wmincident");
        try
        {
            recording.Save(path);
            var loaded = IncidentRecording.Load(path);
            Assert.Multiple(() =>
            {
                Assert.That(loaded.Metric, Is.EqualTo(CaptureMetric.Cpu));
                Assert.That(loaded.Trigger!.Metric, Is.EqualTo(CaptureMetric.AppNotResponding));
                Assert.That(loaded.Trigger.ProcessName, Is.EqualTo("editor"));
                Assert.That(loaded.Observations[^1].Sample.Processes.Single().NotResponding, Is.True);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void ACollectorKeepsAReadingExactlyFifteenSecondsAfterTheTrigger()
    {
        // Dividing each timestamp into seconds first misjudged this boundary for some of these start ticks.
        for (var i = 0; i < 2000; i++)
        {
            var start = 300 * Stopwatch.Frequency + i * 1_000_003L;
            var collector = new IncidentCollector(new CaptureRuleSetting(CaptureMetric.Cpu, true, 90, 1), true, 0);

            bool Observe(int second)
            {
                var sample = new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(second), 95, [], 0,
                    MonotonicTimestamp: start + second * Stopwatch.Frequency) { IntervalSeconds = 1 };
                return collector.Observe(sample, sample, null, null);
            }

            Assert.That(Observe(0), Is.False);
            Assert.That(Observe(1), Is.False);
            var fired = collector.CreateRecording()!;
            var last = (int)(fired.Observations[fired.SelectedIndex].Sample.Timestamp - DateTimeOffset.UnixEpoch)
                .TotalSeconds + 15;
            Assert.That(Observe(last), Is.True);
            Assert.That(collector.CreateRecording()!.Observations, Has.Length.EqualTo(3), $"start tick {start}");
        }
    }

    private static CaptureRuleSetting Rule(int seconds) => new(CaptureMetric.AppNotResponding, true, 1, seconds);

    private static CaptureRules Rules(int seconds) => new([Rule(seconds)], TimeSpan.Zero, 1);

    /// <summary>One sample per character: x frozen, . responding, ? unreadable windows, - a gap.</summary>
    private static List<(int Second, CaptureFired Fired)> Feed(CaptureRules rules, string states, int start = 0)
    {
        var fired = new List<(int, CaptureFired)>();
        for (var i = 0; i < states.Length; i++)
        {
            var second = start + i;
            var sample = states[i] switch
            {
                '-' => new MonitorSample(Anchor.AddSeconds(second), null, [], 0, true, Moment(second)),
                '?' => Sample(second, App(1, 10, "editor", false) with { HasAppWindow = null }),
                var state => Sample(second, App(1, 10, "editor", state == 'x'))
            };
            fired.AddRange(rules.Observe(sample).Select(capture => (second, capture)));
        }

        return fired;
    }

    private static MonitorSample Sample(int second, params ProcessUsage[] processes) =>
        new(Anchor.AddSeconds(second), 10, processes, 0, false, Moment(second)) { IntervalSeconds = 1 };

    private static long Moment(int second) => Stopwatch.Frequency * (second + 1);

    private static ProcessUsage App(int id, long created, string name, bool frozen) =>
        new(id, created, name, 0) { HasAppWindow = true, HasHadAppWindow = true, NotResponding = frozen };
}
