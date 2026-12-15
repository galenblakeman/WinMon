using System.Diagnostics;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
public sealed class CaptureRulesTests
{
    [TestCase(CaptureMetric.CommitUtilizationPercent)]
    [TestCase(CaptureMetric.PagingReadsPerSecond)]
    public void MemoryPressureRequiresConsecutiveValidReadings(CaptureMetric metric)
    {
        var rules = Rules(Rule(metric, 90, 2));
        MonitorSample Reading(int second, int? value) => Sample(second, 10, []) with
        {
            Resources = new ResourceSample
            {
                CommittedBytes = (ulong?)value, CommitLimitBytes = 100, PagingReadsPerSecond = value
            }
        };

        Assert.That(rules.Observe(Reading(0, 97)), Is.Empty);
        Assert.That(rules.Observe(Reading(1, null)), Is.Empty);
        Assert.That(rules.Observe(Reading(2, 95)), Is.Empty);
        Assert.That(rules.Observe(Reading(3, 98)).Single().Run, Is.EqualTo(new[] { 95d, 98d }));
    }

    [Test]
    public void ProbeLatencyCountsOnlyCompletedRepliesForTheConfiguredTarget()
    {
        var rules = Rules(Rule(CaptureMetric.NetworkProbeLatency, 100, 2) with { Target = "gateway" });
        var fired = new List<CaptureFired>();
        for (var second = 0; second <= 60; second++)
        {
            var probe = second switch
            {
                0 => new NetworkProbeReading("gateway", NetworkProbeOutcome.Reply, 130),
                5 or 20 or 50 => new NetworkProbeReading("other", NetworkProbeOutcome.Reply, 900),
                15 => new NetworkProbeReading("gateway", NetworkProbeOutcome.Timeout, null),
                30 => new NetworkProbeReading("gateway", NetworkProbeOutcome.Reply, 150),
                45 => new NetworkProbeReading("GATEWAY", NetworkProbeOutcome.Reply, 140),
                60 => new NetworkProbeReading("gateway", NetworkProbeOutcome.Reply, 190),
                _ => null
            };
            fired.AddRange(rules.Observe(Sample(second, 10, []) with { Resources = new ResourceSample { NetworkProbe = probe } }));
        }

        var capture = fired.Single();
        Assert.That(capture.Fired.Timestamp, Is.EqualTo(Anchor.AddSeconds(45)));
        Assert.That(capture.Run, Is.EqualTo(new[] { 150d, 140d }));
        Assert.That(capture.Peak.Timestamp, Is.EqualTo(Anchor.AddSeconds(30)));
    }

    [Test]
    public void ProbeTimeoutRunsAreIndependentAndBreakOnUnavailableOrStalledProbes()
    {
        var rule = Rule(CaptureMetric.NetworkProbeTimeout, 1, 2);
        var rules = new CaptureRules([rule with { Target = "a" }, rule with { Target = "b" }],
            TimeSpan.FromMinutes(5), 4);
        var readings = new Dictionary<int, NetworkProbeReading>
        {
            [0] = new("a", NetworkProbeOutcome.Timeout, null),
            [5] = new("b", NetworkProbeOutcome.Timeout, null),
            [10] = new("a", NetworkProbeOutcome.Unavailable, null),
            [15] = new("b", NetworkProbeOutcome.Timeout, null),
            [20] = new("a", NetworkProbeOutcome.Timeout, null),
            [45] = new("a", NetworkProbeOutcome.Timeout, null),
            [50] = new("a", NetworkProbeOutcome.Timeout, null)
        };
        var fired = new List<CaptureFired>();
        for (var second = 0; second <= 50; second++)
        {
            var sample = Sample(second, 10, []) with
            {
                Resources = new ResourceSample { NetworkProbe = readings.GetValueOrDefault(second) }
            };
            fired.AddRange(rules.Observe(sample));
        }

        Assert.That(fired.Select(capture => (capture.Rule.Target, capture.Fired.Timestamp)),
            Is.EqualTo(new[] { ("b", Anchor.AddSeconds(15)), ("a", Anchor.AddSeconds(50)) }));
    }

    [Test]
    public void ApplicationNetworkThresholdUsesMegabitsPerSecond()
    {
        var process = new ProcessUsage(42, 100, "worker", 0);
        var rules = Rules(Rule(CaptureMetric.ApplicationNetwork, 50, 1) with { Target = "worker" });

        IReadOnlyList<CaptureFired> Observe(int second, double bytesPerSecond)
        {
            return rules.Observe(
                new MonitorSample(Anchor.AddSeconds(second), 10, [process], 0), network:
                new ProcessNetworkFrame(second, 1, ProcessNetworkQuality.Provisional,
                    [new(process.ProcessId, process.CreationTicks, 0, 0, bytesPerSecond, 0)]));
        }

        Assert.That(Observe(0, 6_000_000), Is.Empty);
        Assert.That(Observe(1, 6_250_000), Is.Empty);
        Assert.That(Observe(2, 6_375_000).Single().Run, Is.EqualTo(new[] { 51d }));
    }

    [TestCase(CaptureMetric.PrimaryDiskLatency, false)]
    [TestCase(CaptureMetric.SecondaryDiskLatency, true)]
    public void DiskLatencyRuleRequiresConsecutiveReadingsFromTheSameVolume(CaptureMetric metric, bool secondary)
    {
        var rules = new CaptureRules([new(metric, true, 25, 2)], TimeSpan.FromMinutes(5), 4);

        MonitorSample Sample(int second, string volume, double? milliseconds)
        {
            return new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(second),
                null, [], 0, MonotonicTimestamp: second * Stopwatch.Frequency)
            {
                Resources = secondary
                    ? new ResourceSample
                        { SecondaryDiskName = volume, SecondaryDiskResponseSeconds = milliseconds / 1000 }
                    : new ResourceSample { DiskName = volume, DiskResponseSeconds = milliseconds / 1000 }
            };
        }

        Assert.That(rules.Observe(Sample(1, "C:", 40)), Is.Empty);
        Assert.That(rules.Observe(Sample(2, "D:", 40)), Is.Empty);
        Assert.That(rules.Observe(Sample(3, "D:", null)), Is.Empty);
        Assert.That(rules.Observe(Sample(4, "D:", 30)), Is.Empty);
        var fired = rules.Observe(Sample(5, "D:", 50)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(fired.Rule.Metric, Is.EqualTo(metric));
            Assert.That(fired.Run, Is.EqualTo(new[] { 30d, 50d }));
            Assert.That(fired.PeakValue, Is.EqualTo(50));
            Assert.That(CaptureRules.Value(metric, Sample(6, "", 90)), Is.Null);
            Assert.That(CaptureRules.Value(metric, Sample(6, "D:", double.NaN)), Is.Null);
        });
    }

    private static readonly DateTimeOffset Anchor = DateTimeOffset.Parse("2026-10-24T14:00:00Z");

    [TestCase(CaptureMetric.Cpu)]
    [TestCase(CaptureMetric.Process)]
    public void SampleStallBreaksAnAboveThresholdRun(CaptureMetric metric)
    {
        var rules = Rules(Rule(metric, 90, 3));
        var process = Process(10, 123, "worker", 25);

        Assert.That(rules.Observe(Sample(0, 99, [process])), Is.Empty);
        Assert.That(rules.Observe(Sample(1, 99, [process])), Is.Empty);
        Assert.That(rules.Observe(Sample(30, 95, [process])), Is.Empty);
        Assert.That(rules.Observe(Sample(31, 95, [process])), Is.Empty);
        Assert.That(rules.Observe(Sample(32, 95, [process])).Single().Peak.Timestamp,
            Is.EqualTo(Anchor.AddSeconds(30)));
    }

    [Test]
    public void Observe_FiresExactlyWhenTheDurationCompletes()
    {
        var rules = Rules(Rule(CaptureMetric.Cpu, 90, 3));

        var fired = Feed(rules, 0, 95, 96, 97, 98);

        Assert.Multiple(() =>
        {
            Assert.That(fired.Select(f => f.Second), Is.EqualTo(new[] { 2 }), "The third consecutive sample fires.");
            Assert.That(fired[0].Fired.Run, Is.EqualTo(new[] { 95d, 96, 97 }));
        });
    }

    [Test]
    public void Observe_TheRunsPeakIsItsHighestSample()
    {
        var rules = Rules(Rule(CaptureMetric.Cpu, 90, 3));

        var fired = Feed(rules, 0, 92, 99, 94).Single().Fired;

        Assert.Multiple(() =>
        {
            Assert.That(fired.PeakValue, Is.EqualTo(99));
            Assert.That(fired.Peak.TotalCpuPercent, Is.EqualTo(99));
            Assert.That(fired.Fired.TotalCpuPercent, Is.EqualTo(94));
        });
    }

    [Test]
    public void Observe_AGapOrMissingReadingBreaksTheRun()
    {
        var rules = Rules(Rule(CaptureMetric.Cpu, 90, 3));

        var fired = Feed(rules, 0, 95, 95, null, 95, 95);

        Assert.That(fired, Is.Empty);
    }

    [Test]
    public void Observe_MemoryCaptureUsesAvailableReadingsWhenCpuIsUnavailable()
    {
        var rules = Rules(Rule(CaptureMetric.Memory, 80, 2), Rule(CaptureMetric.Cpu, 80, 2));
        var partial = new MonitorSample(Anchor, null, [], 0)
        {
            Resources = new ResourceSample { TotalMemoryBytes = 100, UsedMemoryBytes = 95 }
        };
        var gap = partial with { Timestamp = Anchor.AddSeconds(1), IsGap = true };

        Assert.That(rules.Observe(partial), Is.Empty);
        Assert.That(rules.Observe(gap), Is.Empty);
        Assert.That(rules.Observe(partial with { Timestamp = Anchor.AddSeconds(2) }), Is.Empty);
        var fired = rules.Observe(partial with { Timestamp = Anchor.AddSeconds(3) }).Single();
        Assert.That(fired.Rule.Metric, Is.EqualTo(CaptureMetric.Memory));
        Assert.That(fired.Run, Is.EqualTo(new[] { 95d, 95d }));
    }

    [Test]
    public void Observe_TheCooldownHoldsASecondFiring()
    {
        // Hysteresis is satisfied after one sample below 85, so only the cooldown can hold the second firing.
        var rules = new CaptureRules([Rule(CaptureMetric.Cpu, 90, 1)], TimeSpan.FromSeconds(10), 4);

        var fired = Feed(rules, 0, 95, 50, 95, 50, 95, 50, 95, 50, 95, 50, 95, 50, 95);

        Assert.That(fired.Select(f => f.Second), Is.EqualTo(new[] { 0, 10 }),
            "Re-armed at once, but held until ten seconds after each firing.");
    }

    [Test]
    public void Observe_HysteresisNeedsTheValueBelowTheMarginForTheDuration()
    {
        var rules = Rules(Rule(CaptureMetric.Cpu, 90, 2));

        // 88 is below the threshold but above 90 − 5, so it never re-arms the rule.
        var hovering = Feed(rules, 0, 95, 95, 88, 88, 88, 95, 95);
        var fresh = Rules(Rule(CaptureMetric.Cpu, 90, 2));
        var recovered = Feed(fresh, 0, 95, 95, 80, 95, 80, 80, 95, 95);

        Assert.Multiple(() =>
        {
            Assert.That(hovering.Select(f => f.Second), Is.EqualTo(new[] { 1 }));
            Assert.That(recovered.Select(f => f.Second), Is.EqualTo(new[] { 1, 7 }),
                "One sample below the margin is not enough; two in a row re-arm it.");
        });
    }

    [Test]
    public void Observe_ALowThresholdCanStillReArm()
    {
        // At 3% a five-point margin would demand a negative reading; the margin is capped at half the threshold.
        var rules = Rules(Rule(CaptureMetric.Cpu, 3, 1));

        var fired = Feed(rules, 0, 10, 2, 10, 1, 10);

        Assert.That(fired.Select(f => f.Second), Is.EqualTo(new[] { 0, 4 }),
            "2% is above 3 − 1.5 and does not re-arm; 1% does.");
    }

    [Test]
    public void Observe_AnyProcessUsesPercentOfOneLogicalProcessor()
    {
        // 6.25% of a 16-processor machine is one full core.
        var rules = new CaptureRules([Rule(CaptureMetric.Process, 90, 2)], TimeSpan.FromMinutes(5), 16);
        CaptureFired? fired = null;
        for (var second = 0; second < 2; second++)
            fired = rules.Observe(Sample(second, 30, [Process(7, 70, "spin", 6.25), Process(8, 80, "idle", 0.5)]))
                .SingleOrDefault() ?? fired;

        Assert.Multiple(() =>
        {
            Assert.That(fired?.Process?.Name, Is.EqualTo("spin"));
            Assert.That(fired?.PeakValue, Is.EqualTo(100));
        });
    }

    [Test]
    public void Observe_AReusedPidStartsAFreshProcessRun()
    {
        var rules = new CaptureRules([Rule(CaptureMetric.Process, 90, 2)], TimeSpan.FromMinutes(5), 1);

        var first = rules.Observe(Sample(0, 30, [Process(7, 70, "old", 95)]));
        var second = rules.Observe(Sample(1, 30, [Process(7, 71, "new", 95)]));
        var third = rules.Observe(Sample(2, 30, [Process(7, 71, "new", 95)]));

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Empty);
            Assert.That(second, Is.Empty, "The new lifetime has only its first sample.");
            Assert.That(third.Single().Process?.CreationTicks, Is.EqualTo(71));
        });
    }

    [Test]
    public void Observe_AProcessGapBreaksItsRun()
    {
        var rules = new CaptureRules([Rule(CaptureMetric.Process, 90, 2)], TimeSpan.Zero, 1);
        var process = Process(7, 70, "spin", 95);

        var beforeGap = rules.Observe(Sample(0, 30, [process]));
        var gap = rules.Observe(new MonitorSample(Anchor.AddSeconds(1), null, [], 0, true,
            Stopwatch.Frequency * 2));
        var afterGap = rules.Observe(Sample(2, 30, [process]));
        var completed = rules.Observe(Sample(3, 30, [process]));

        Assert.Multiple(() =>
        {
            Assert.That(beforeGap, Is.Empty);
            Assert.That(gap, Is.Empty);
            Assert.That(afterGap, Is.Empty, "A gap cannot supply the second consecutive reading.");
            Assert.That(completed.Single().Run, Is.EqualTo(new[] { 95d, 95d }));
        });
    }

    [Test]
    public void Observe_AProcessGapDoesNotRearmAnAlreadyFiredLifetime()
    {
        var rules = new CaptureRules([Rule(CaptureMetric.Process, 90, 2)], TimeSpan.Zero, 1);
        var process = Process(7, 70, "spin", 95);

        rules.Observe(Sample(0, 30, [process]));
        var initial = rules.Observe(Sample(1, 30, [process]));
        rules.Observe(new MonitorSample(Anchor.AddSeconds(2), null, [], 0, true,
            Stopwatch.Frequency * 3));
        var afterGap = rules.Observe(Sample(3, 30, [process]));
        var continued = rules.Observe(Sample(4, 30, [process]));

        Assert.Multiple(() =>
        {
            Assert.That(initial, Has.Count.EqualTo(1));
            Assert.That(afterGap, Is.Empty);
            Assert.That(continued, Is.Empty, "The gap must not make the same lifetime eligible again.");
        });
    }

    [Test]
    public void Observe_AValidSampleWithoutAProcessEndsItsRun()
    {
        var rules = new CaptureRules([Rule(CaptureMetric.Process, 90, 2)], TimeSpan.Zero, 1);
        var process = Process(7, 70, "spin", 95);

        rules.Observe(Sample(0, 30, [process]));
        rules.Observe(Sample(1, 30, []));
        var returned = rules.Observe(Sample(2, 30, [process]));
        var completed = rules.Observe(Sample(3, 30, [process]));

        Assert.Multiple(() =>
        {
            Assert.That(returned, Is.Empty);
            Assert.That(completed.Single().Process, Is.EqualTo(process));
        });
    }

    [Test]
    public void Observe_ResourceRulesCanFireOnTheSameSample()
    {
        var rules = Rules(Rule(CaptureMetric.Cpu, 90, 2), Rule(CaptureMetric.Memory, 80, 2));
        var first = Sample(0, 95, []) with
        {
            Resources = new ResourceSample { TotalMemoryBytes = 100, UsedMemoryBytes = 85 }
        };
        var second = Sample(1, 96, []) with
        {
            Resources = new ResourceSample { TotalMemoryBytes = 100, UsedMemoryBytes = 86 }
        };

        Assert.That(rules.Observe(first), Is.Empty);
        var fired = rules.Observe(second);

        Assert.Multiple(() =>
        {
            Assert.That(fired.Select(result => result.Rule.Metric),
                Is.EqualTo(new[] { CaptureMetric.Cpu, CaptureMetric.Memory }));
            Assert.That(fired.Select(result => result.Run),
                Is.EqualTo(new[] { new[] { 95d, 96d }, new[] { 85d, 86d } }));
        });
    }

    [Test]
    public void Observe_IgnoresDisabledRulesAndAnUnconfiguredSecondDisk()
    {
        var rules = new CaptureRules(
        [
            Rule(CaptureMetric.Cpu, 50, 1) with { Enabled = false },
            Rule(CaptureMetric.SecondaryDisk, 50, 1)
        ], TimeSpan.FromMinutes(5), 1);

        var sample = Sample(0, 99, []) with
        {
            Resources = new ResourceSample { SecondaryDiskActivePercent = 99, SecondaryDiskName = "" }
        };

        Assert.That(rules.Observe(sample), Is.Empty);
    }

    [Test]
    public void Value_NetworkIsTheBusierDirectionInMbps()
    {
        var sample = Sample(0, 10, []) with
        {
            Resources = new ResourceSample { ReceiveBytesPerSecond = 2_500_000, SendBytesPerSecond = 125_000 }
        };

        Assert.That(CaptureRules.Value(CaptureMetric.Network, sample), Is.EqualTo(20));
    }

    [Test]
    public void Normalized_ClampsThresholdsAndDurations()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Rule(CaptureMetric.Cpu, 500, 0).Normalized(), Is.EqualTo(Rule(CaptureMetric.Cpu, 100, 1)));
            Assert.That(Rule(CaptureMetric.Network, double.NaN, 999).Normalized(),
                Is.EqualTo(Rule(CaptureMetric.Network, 50, 300)));
        });
    }

    private static CaptureRules Rules(params CaptureRuleSetting[] rules)
    {
        return new CaptureRules(rules, TimeSpan.Zero, 4);
    }

    private static CaptureRuleSetting Rule(CaptureMetric metric, double threshold, int seconds)
    {
        return new CaptureRuleSetting(metric, true, threshold, seconds);
    }

    private static List<(int Second, CaptureFired Fired)> Feed(CaptureRules rules, int start, params double?[] cpu)
    {
        var fired = new List<(int, CaptureFired)>();
        for (var i = 0; i < cpu.Length; i++)
        {
            var sample = cpu[i] is { } value
                ? Sample(start + i, value, [])
                : new MonitorSample(Anchor.AddSeconds(start + i), null, [], 0, true,
                    Stopwatch.Frequency * (start + i + 1));
            fired.AddRange(rules.Observe(sample).Select(f => (start + i, f)));
        }

        return fired;
    }

    private static MonitorSample Sample(int second, double cpu, IReadOnlyList<ProcessUsage> processes)
    {
        return new MonitorSample(Anchor.AddSeconds(second), cpu, processes, 0, false,
            Stopwatch.Frequency * (second + 1));
    }

    private static ProcessUsage Process(int id, long creation, string name, double cpu)
    {
        return new ProcessUsage(id, creation, name, cpu);
    }
}
