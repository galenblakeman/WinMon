using System.Diagnostics;
using System.IO.Compression;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
public sealed class ResourceTrendArchiveTests
{
    [Test]
    [Category("Integration")]
    public async Task NetworkProbeMinutesKeepTargetsAndOutcomesSeparateFromTraffic()
    {
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var archive = new ResourceTrendArchive();
        Add(1, "router.example", NetworkProbeOutcome.Reply, 12);
        Add(2, "router.example", NetworkProbeOutcome.Reply, 18);
        Add(3, "remote.example", NetworkProbeOutcome.Unavailable, null);
        Add(60, "router.example", NetworkProbeOutcome.Timeout, null, 2);
        var folder = Directory.CreateTempSubdirectory("WinMonProbeTrends-");
        try
        {
            var path = Path.Combine(folder.FullName, "resource-trends.json.gz");
            await ResourceTrendArchive.SaveAsync(path, archive.Snapshot());
            var bucket = (await ResourceTrendArchive.LoadAsync(path)).Snapshot().Buckets.Single();
            var query = (await ResourceTrendArchive.ReadBucketsAsync(path)).Single();
            Assert.That(query.Values, Is.EquivalentTo(bucket.Values));
            Assert.That(query.NetworkProbes, Is.EquivalentTo(bucket.NetworkProbes!));
            var probes = bucket.NetworkProbes!.ToDictionary(probe => probe.Target);
            Assert.Multiple(() =>
            {
                Assert.That(bucket.StartUtc, Is.EqualTo(start));
                Assert.That(bucket.Values[ResourceTrendMetric.Receive].Average, Is.EqualTo(2048));
                Assert.That(probes["router.example"],
                    Is.EqualTo(new NetworkProbeMinute("router.example", 2, 1, 0, 30, 18)));
                Assert.That(probes["router.example"].AverageRoundTripMilliseconds, Is.EqualTo(15));
                Assert.That(probes["remote.example"],
                    Is.EqualTo(new NetworkProbeMinute("remote.example", 0, 0, 1, 0, null)));
                Assert.That(probes["remote.example"].AverageRoundTripMilliseconds, Is.Null);
            });
        }
        finally
        {
            folder.Delete(true);
        }

        void Add(int second, string target, NetworkProbeOutcome outcome, long? latency, double interval = 1)
        {
            archive.Add(new MonitorSample(start.AddSeconds(second), null, [], 0)
            {
                IntervalSeconds = interval,
                Resources = new ResourceSample
                {
                    NetworkId = "eth", NetworkName = "Ethernet", ReceiveBytesPerSecond = 2048,
                    NetworkProbe = new(target, outcome, latency)
                }
            });
        }
    }

    [Test]
    [Category("Integration")]
    public async Task MemoryPressureTrendsRoundTripWithIndependentReadingsAndCoverage()
    {
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var archive = new ResourceTrendArchive();
        Add(1, 1, new()
        {
            UsedMemoryBytes = 50, TotalMemoryBytes = 100, CommittedBytes = 200, CommitLimitBytes = 400,
            PagingReadsPerSecond = 0
        });
        Add(3, 2, new() { UsedMemoryBytes = 25, TotalMemoryBytes = 100, CommittedBytes = 416, CommitLimitBytes = 400 });
        Add(4, 1, new()
        {
            UsedMemoryBytes = 10, TotalMemoryBytes = 100, CommittedBytes = 100, CommitLimitBytes = 0,
            PagingReadsPerSecond = 30
        });
        Add(5, 1, new() { PagingReadsPerSecond = -1 });
        var folder = Directory.CreateTempSubdirectory("WinMonMemoryTrends-");
        try
        {
            var path = Path.Combine(folder.FullName, "resource-trends.json.gz");
            await ResourceTrendArchive.SaveAsync(path, archive.Snapshot());
            var readings = (await ResourceTrendArchive.LoadAsync(path)).Snapshot().Buckets.Single().Values;
            var commit = readings[ResourceTrendMetric.CommitUtilizationPercent];
            var paging = readings[ResourceTrendMetric.PagingReadsPerSecond];
            var physical = readings[ResourceTrendMetric.MemoryPercent];
            Assert.Multiple(() =>
            {
                Assert.That(commit.Average, Is.EqualTo(86));
                Assert.That(commit.Maximum, Is.EqualTo(104));
                Assert.That(commit.PeakUtcTicks, Is.EqualTo(start.AddSeconds(3).UtcTicks));
                Assert.That(commit.ObservedSeconds, Is.EqualTo(3));
                Assert.That(paging.Average, Is.EqualTo(15));
                Assert.That(paging.Minimum, Is.Zero);
                Assert.That(paging.Maximum, Is.EqualTo(30));
                Assert.That(paging.PeakUtcTicks, Is.EqualTo(start.AddSeconds(4).UtcTicks));
                Assert.That(paging.ObservedSeconds, Is.EqualTo(2));
                Assert.That(physical.Average, Is.EqualTo(27.5));
                Assert.That(physical.ObservedSeconds, Is.EqualTo(4));
            });
        }
        finally
        {
            folder.Delete(true);
        }

        void Add(int second, double interval, ResourceSample readings)
        {
            archive.Add(new MonitorSample(start.AddSeconds(second), null, [], 0)
                { IntervalSeconds = interval, Resources = readings });
        }
    }

    [Test]
    public void HistoricalReadsFilterTheirRangeWithoutDiscardingNewerBuckets()
    {
        var archive = new ResourceTrendArchive();
        var anchor = DateTimeOffset.UnixEpoch.AddDays(1);
        archive.Add(Sample(1, 10, anchor.AddSeconds(1)));
        archive.Add(Sample(1, 90, anchor.AddHours(1).AddSeconds(1)));
        var historicalEnd = anchor.AddMinutes(5);

        Assert.That(archive.GetBuckets(historicalEnd, TimeSpan.FromMinutes(5)).Select(bucket => bucket.StartUtc),
            Is.EqualTo(new[] { anchor }));
        Assert.That(archive.Snapshot(historicalEnd).Buckets.Select(bucket => bucket.StartUtc),
            Is.EqualTo(new[] { anchor }));
        Assert.That(archive.Snapshot().Buckets.Select(bucket => bucket.StartUtc),
            Is.EqualTo(new[] { anchor, anchor.AddHours(1) }));
    }

    [Test]
    public void DiskResponseTrendsKeepPerVolumeAveragesAndPeaksInMilliseconds()
    {
        var archive = new ResourceTrendArchive();
        var anchor = DateTimeOffset.UnixEpoch;
        var resource = new ResourceSample
        {
            DiskName = "C:", DiskResponseSeconds = .002,
            SecondaryDiskName = "D:", SecondaryDiskResponseSeconds = .020
        };
        archive.Add(Sample(1, 0, anchor.AddSeconds(1)) with { Resources = resource });
        archive.Add(Sample(1, 0, anchor.AddSeconds(2)) with
        {
            Resources = resource with
            {
                DiskResponseSeconds = .038, SecondaryDiskResponseSeconds = null
            }
        });
        archive.Add(Sample(1, 0, anchor.AddSeconds(61)) with { Resources = resource with { DiskName = "E:" } });

        var buckets = archive.Snapshot().Buckets;
        var primary = buckets[0].Values[ResourceTrendMetric.PrimaryDiskLatency];
        var secondary = buckets[0].Values[ResourceTrendMetric.SecondaryDiskLatency];
        Assert.Multiple(() =>
        {
            Assert.That(primary.Average, Is.EqualTo(20));
            Assert.That(primary.Maximum, Is.EqualTo(38));
            Assert.That(secondary.Average, Is.EqualTo(20));
            Assert.That(secondary.ObservedSeconds, Is.EqualTo(1));
            Assert.That(buckets[1].Values[ResourceTrendMetric.PrimaryDiskLatency].DeviceLabel, Is.EqualTo("E:"));
            Assert.That(buckets[1].Values[ResourceTrendMetric.PrimaryDiskLatency].Break,
                Is.EqualTo(ResourceTrendBreak.ResourceChanged));
        });
    }

    [TestCase(-0.0001)]
    [TestCase(0.0001)]
    public void Add_JitteredWallClock_KeepsElapsedTimeCoverage(double jitter)
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10, DateTimeOffset.UnixEpoch.AddSeconds(1), Stopwatch.Frequency));
        archive.Add(Sample(1, 90, DateTimeOffset.UnixEpoch.AddSeconds(2 + jitter), 2 * Stopwatch.Frequency));
        archive.Add(Sample(1, 10, DateTimeOffset.UnixEpoch.AddSeconds(3), 3 * Stopwatch.Frequency));

        var value = archive.Snapshot().Buckets.Single().Values[ResourceTrendMetric.Cpu];
        Assert.Multiple(() =>
        {
            Assert.That(value.ObservedSeconds, Is.EqualTo(3));
            Assert.That(value.Average, Is.EqualTo(110d / 3).Within(1e-10));
        });
    }

    [TestCase(1)]
    [TestCase(2)]
    public void Add_DuplicateOrBackwardElapsedClock_RejectsTheObservation(int currentSecond)
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10, DateTimeOffset.UnixEpoch.AddSeconds(1), 2 * Stopwatch.Frequency));
        archive.Add(Sample(1, 90, DateTimeOffset.UnixEpoch.AddSeconds(2), currentSecond * Stopwatch.Frequency));

        var value = archive.Snapshot().Buckets.Single().Values[ResourceTrendMetric.Cpu];
        Assert.That(value.ObservedSeconds, Is.EqualTo(1));
        Assert.That(value.Average, Is.EqualTo(10));
    }

    [Test]
    public void Add_OverlappingElapsedInterval_RejectsItAndKeepsTheNextValidReading()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10, DateTimeOffset.UnixEpoch.AddSeconds(2), 2 * Stopwatch.Frequency));
        archive.Add(Sample(2, 90, DateTimeOffset.UnixEpoch.AddSeconds(4), 3 * Stopwatch.Frequency));
        archive.Add(Sample(1, 20, DateTimeOffset.UnixEpoch.AddSeconds(5), 4 * Stopwatch.Frequency));

        var value = archive.Snapshot().Buckets.Single().Values[ResourceTrendMetric.Cpu];
        Assert.That(value.ObservedSeconds, Is.EqualTo(2));
        Assert.That(value.Average, Is.EqualTo(15));
    }

    [Test]
    public void Add_JitterAcrossMinuteBoundaries_KeepsEveryMinuteValidForSaving()
    {
        var archive = new ResourceTrendArchive();
        for (var second = 1; second <= 120; second++)
            archive.Add(Sample(1, 42,
                DateTimeOffset.UnixEpoch.AddSeconds(second + (second % 2 == 0 ? 0.0001 : -0.0001)),
                second * Stopwatch.Frequency));

        var state = archive.Snapshot(DateTimeOffset.UnixEpoch.AddMinutes(3));
        var values = state.Buckets.Select(bucket => bucket.Values[ResourceTrendMetric.Cpu]).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(values.Sum(value => value.ObservedSeconds), Is.EqualTo(120).Within(0.001));
            Assert.That(values.All(value => value.ObservedSeconds <= 60), Is.True);
            Assert.That(values.All(value => Math.Abs(value.Average!.Value - 42) < 1e-10), Is.True);
            Assert.That(() => ResourceTrendArchive.Restore(state), Throws.Nothing);
        });
    }

    [Test]
    public void Add_UnequalIntervals_UsesWeightedAverage()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10));
        archive.Add(Sample(3, 50, DateTimeOffset.UnixEpoch.AddSeconds(4)));

        var value = archive.Snapshot().Buckets.Single().Values[ResourceTrendMetric.Cpu];

        Assert.Multiple(() =>
        {
            Assert.That(value.Average, Is.EqualTo(40));
            Assert.That(value.ObservedSeconds, Is.EqualTo(4));
            Assert.That(value.Minimum, Is.EqualTo(10));
            Assert.That(value.Maximum, Is.EqualTo(50));
            Assert.That(value.PeakUtcTicks, Is.EqualTo(DateTimeOffset.UnixEpoch.AddSeconds(4).UtcTicks));
        });
    }

    [Test]
    public void Add_IntervalCrossingMinute_SplitsWeightedValue()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(4, 30, DateTimeOffset.UnixEpoch.AddMinutes(1).AddSeconds(2)));

        var buckets = archive.Snapshot().Buckets;

        Assert.Multiple(() =>
        {
            Assert.That(buckets, Has.Length.EqualTo(2));
            Assert.That(buckets[0].Values[ResourceTrendMetric.Cpu].ObservedSeconds, Is.EqualTo(2));
            Assert.That(buckets[1].Values[ResourceTrendMetric.Cpu].ObservedSeconds, Is.EqualTo(2));
            Assert.That(buckets.Select(bucket => bucket.Values[ResourceTrendMetric.Cpu].PeakUtcTicks),
                Is.All.EqualTo(DateTimeOffset.UnixEpoch.AddSeconds(62).UtcTicks));
        });
    }

    [Test]
    public void Add_IntervalCrossingMinuteRetainsEveryDiskReadingWithItsOwnVolume()
    {
        var archive = new ResourceTrendArchive();
        var end = DateTimeOffset.UnixEpoch.AddSeconds(62);
        archive.Add(Sample(4, 30, end) with
        {
            Resources = new ResourceSample
            {
                DiskName = "C:", DiskActivePercent = 10, DiskReadBytesPerSecond = 20,
                DiskWriteBytesPerSecond = 30, DiskResponseSeconds = .004,
                SecondaryDiskName = "D:", SecondaryDiskActivePercent = 40, SecondaryDiskReadBytesPerSecond = 50,
                SecondaryDiskWriteBytesPerSecond = 60, SecondaryDiskResponseSeconds = .008
            }
        });
        var buckets = archive.Snapshot().Buckets;
        (ResourceTrendMetric Metric, double Value, string Volume)[] readings =
        [
            (ResourceTrendMetric.PrimaryDiskActive, 10, "C:"), (ResourceTrendMetric.PrimaryDiskRead, 20, "C:"),
            (ResourceTrendMetric.PrimaryDiskWrite, 30, "C:"), (ResourceTrendMetric.PrimaryDiskLatency, 4, "C:"),
            (ResourceTrendMetric.SecondaryDiskActive, 40, "D:"), (ResourceTrendMetric.SecondaryDiskRead, 50, "D:"),
            (ResourceTrendMetric.SecondaryDiskWrite, 60, "D:"), (ResourceTrendMetric.SecondaryDiskLatency, 8, "D:")
        ];

        Assert.That(buckets.Select(bucket => bucket.StartUtc),
            Is.EqualTo(new[] { DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(1) }));
        foreach (var bucket in buckets)
        foreach (var (metric, expected, volume) in readings)
        {
            var value = bucket.Values[metric];
            Assert.Multiple(() =>
            {
                Assert.That(value.ObservedSeconds, Is.EqualTo(2), metric.ToString());
                Assert.That(value.Average, Is.EqualTo(expected), metric.ToString());
                Assert.That(value.Maximum, Is.EqualTo(expected), metric.ToString());
                Assert.That(value.PeakUtcTicks, Is.EqualTo(end.UtcTicks), metric.ToString());
                Assert.That(value.DeviceId, Is.EqualTo(volume), metric.ToString());
                Assert.That(value.Break, Is.EqualTo(ResourceTrendBreak.None), metric.ToString());
            });
        }
    }

    [Test]
    [Category("Integration")]
    public async Task BriefPeakAndItsTimestampSurviveSaveAndRestore()
    {
        var archive = new ResourceTrendArchive();
        for (var second = 1; second <= 59; second++)
            archive.Add(Sample(1, second == 5 ? 98 : 2, DateTimeOffset.UnixEpoch.AddSeconds(second)));
        var path = Path.Combine(Path.GetTempPath(), $"WinMon-trends-{Guid.NewGuid():N}.json.gz");
        try
        {
            await ResourceTrendArchive.SaveAsync(path, archive.Snapshot());
            var restored = await ResourceTrendArchive.LoadAsync(path);
            var value = restored.Snapshot().Buckets.Single().Values[ResourceTrendMetric.Cpu];
            Assert.Multiple(() =>
            {
                Assert.That(value.Average, Is.LessThan(4));
                Assert.That(value.Maximum, Is.EqualTo(98));
                Assert.That(value.PeakUtcTicks, Is.EqualTo(DateTimeOffset.UnixEpoch.AddSeconds(5).UtcTicks));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void LegacyPartialMinuteKeepsUnknownPeakWhenMoreSamplesArrive()
    {
        var anchor = DateTimeOffset.UnixEpoch;
        var values = new Dictionary<ResourceTrendMetric, ResourceTrendValue>
        {
            [ResourceTrendMetric.Cpu] = new(20, 1, 20, 20, "", ResourceTrendBreak.None)
        };
        var restored =
            ResourceTrendArchive.Restore(new ResourceTrendArchiveState(2, anchor.AddSeconds(1), [new(anchor, values)]));
        restored.Add(Sample(1, 90, anchor.AddSeconds(2)));
        restored.Add(Sample(1, 60, anchor.AddSeconds(61)));
        var buckets = restored.Snapshot().Buckets;
        Assert.Multiple(() =>
        {
            Assert.That(buckets[0].Values[ResourceTrendMetric.Cpu].Average, Is.EqualTo(55));
            Assert.That(buckets[0].Values[ResourceTrendMetric.Cpu].PeakUtcTicks, Is.Null);
            Assert.That(buckets[0].Values.ContainsKey(ResourceTrendMetric.CommitUtilizationPercent), Is.False);
            Assert.That(buckets[0].Values.ContainsKey(ResourceTrendMetric.PagingReadsPerSecond), Is.False);
            Assert.That(buckets[1].Values[ResourceTrendMetric.Cpu].PeakUtcTicks,
                Is.EqualTo(anchor.AddSeconds(61).UtcTicks));
        });
    }

    [Test]
    public void Add_UnavailableMetric_DoesNotSuppressAvailableMetrics()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 20) with { Resources = new ResourceSample { UsedMemoryBytes = 12_000 } });

        var values = archive.Snapshot().Buckets.Single().Values;

        Assert.Multiple(() =>
        {
            Assert.That(values[ResourceTrendMetric.Cpu].Average, Is.EqualTo(20));
            Assert.That(values[ResourceTrendMetric.MemoryBytes].Average, Is.EqualTo(12_000));
            Assert.That(values.ContainsKey(ResourceTrendMetric.Gpu), Is.False);
        });
    }

    [Test]
    public void Add_ResourceChangesWithinMinute_MarksOnlyThatMetricAsBreak()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10) with { Resources = new ResourceSample { DiskName = "C:", DiskActivePercent = 20 } });
        archive.Add(Sample(1, 10, DateTimeOffset.UnixEpoch.AddSeconds(2)) with
        {
            Resources = new ResourceSample { DiskName = "D:", DiskActivePercent = 30 }
        });

        var values = archive.Snapshot().Buckets.Single().Values;

        Assert.Multiple(() =>
        {
            Assert.That(values[ResourceTrendMetric.PrimaryDiskActive].Break,
                Is.EqualTo(ResourceTrendBreak.ResourceChanged));
            Assert.That(values[ResourceTrendMetric.PrimaryDiskActive].Average, Is.Null);
            Assert.That(values[ResourceTrendMetric.Cpu].Average, Is.EqualTo(10));
        });
    }

    [Test]
    public void Add_ResourceChangesBetweenMinutes_BreaksNewDeviceAndKeepsItsFriendlyLabel()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10) with
        {
            Resources = new ResourceSample
                { NetworkId = "ethernet-a", NetworkName = "Ethernet", ReceiveBytesPerSecond = 20 }
        });
        archive.Add(Sample(1, 10, DateTimeOffset.UnixEpoch.AddMinutes(1).AddSeconds(1)) with
        {
            Resources = new ResourceSample
                { NetworkId = "ethernet-b", NetworkName = "Ethernet 2", ReceiveBytesPerSecond = 30 }
        });

        var value = archive.Snapshot().Buckets.Last().Values[ResourceTrendMetric.Receive];

        Assert.Multiple(() =>
        {
            Assert.That(value.Break, Is.EqualTo(ResourceTrendBreak.ResourceChanged));
            Assert.That(value.DeviceLabel, Is.EqualTo("Ethernet 2"));
            Assert.That(value.DeviceId, Is.EqualTo("ethernet-b"));
        });
    }

    [Test]
    public void BreakContinuity_PreservesTheNextReadingAndMarksItAsDisconnected()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10));
        archive.BreakContinuity();
        archive.Add(Sample(1, 20, DateTimeOffset.UnixEpoch.AddSeconds(2)));

        var value = archive.Snapshot().Buckets.Single().Values[ResourceTrendMetric.Cpu];

        Assert.Multiple(() =>
        {
            Assert.That(value.Break, Is.EqualTo(ResourceTrendBreak.CollectionRestart));
            Assert.That(value.Average, Is.EqualTo(15));
            Assert.That(value.ObservedSeconds, Is.EqualTo(2));
        });
    }

    [Test]
    public void Add_GapOrOverlap_DoesNotInventCoverage()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(2, 10, DateTimeOffset.UnixEpoch.AddSeconds(2)));
        archive.Add(Sample(2, 30, DateTimeOffset.UnixEpoch.AddSeconds(3)));
        archive.Add(Sample(2, 10, DateTimeOffset.UnixEpoch.AddSeconds(5)) with { IsGap = true });

        var value = archive.Snapshot().Buckets.Single().Values[ResourceTrendMetric.Cpu];

        Assert.Multiple(() =>
        {
            Assert.That(value.Break, Is.EqualTo(ResourceTrendBreak.None));
            Assert.That(value.ObservedSeconds, Is.EqualTo(2));
        });
    }

    [Test]
    public void Add_RepeatedOverlaps_AreIgnoredWithoutPoisoningLaterCoverage()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10));
        archive.Add(Sample(1, 30));
        archive.Add(Sample(1, 30));
        archive.Add(Sample(1, 20, DateTimeOffset.UnixEpoch.AddSeconds(2)));

        var value = archive.Snapshot().Buckets.Single().Values[ResourceTrendMetric.Cpu];

        Assert.Multiple(() =>
        {
            Assert.That(value.Average, Is.EqualTo(15));
            Assert.That(value.ObservedSeconds, Is.EqualTo(2));
        });
    }

    [Test]
    public void Add_BackwardWallClockWithNewerMonotonicTime_MarksTheOldSegmentWithoutRejectingIt()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10, DateTimeOffset.UnixEpoch.AddMinutes(2), Stopwatch.Frequency));
        archive.Add(Sample(1, 20, DateTimeOffset.UnixEpoch.AddSeconds(1), 2 * Stopwatch.Frequency));
        archive.Add(Sample(1, 30, DateTimeOffset.UnixEpoch.AddSeconds(2), 3 * Stopwatch.Frequency));

        var buckets = archive.Snapshot(DateTimeOffset.UnixEpoch.AddMinutes(2)).Buckets;

        Assert.That(
            buckets.Single(bucket => bucket.StartUtc == DateTimeOffset.UnixEpoch).Values[ResourceTrendMetric.Cpu].Break,
            Is.EqualTo(ResourceTrendBreak.ClockChanged));
    }

    [Test]
    public void Add_AfterTheClockMovesBack_DropsFutureBuckets()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10, DateTimeOffset.UnixEpoch.AddMinutes(5), Stopwatch.Frequency));
        archive.Add(Sample(1, 20, DateTimeOffset.UnixEpoch.AddSeconds(10), 2 * Stopwatch.Frequency));

        Assert.That(archive.Snapshot(DateTimeOffset.UnixEpoch.AddMinutes(10)).Buckets.Select(bucket => bucket.StartUtc),
            Is.EqualTo(new[] { DateTimeOffset.UnixEpoch }));
    }

    [Test]
    public void Add_ExceedsSevenDays_PrunesOldBuckets()
    {
        var archive = new ResourceTrendArchive();
        for (var minute = 0; minute <= ResourceTrendArchive.RetainedMinutes; minute++)
            archive.Add(Sample(1, 10, DateTimeOffset.UnixEpoch.AddMinutes(minute + 1)));

        var buckets = archive.Snapshot().Buckets;

        Assert.Multiple(() =>
        {
            Assert.That(buckets.Length, Is.LessThanOrEqualTo(ResourceTrendArchive.RetainedMinutes));
            Assert.That(buckets[0].StartUtc, Is.GreaterThanOrEqualTo(DateTimeOffset.UnixEpoch.AddMinutes(2)));
        });
    }

    [Test]
    public void Restore_ClockBehindTheSavedEnd_KeepsSavedMinutesUntilTheClockPassesIt()
    {
        var start = DateTimeOffset.UnixEpoch.AddYears(50);
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10, start.AddMinutes(10).AddSeconds(1)));
        var restored = ResourceTrendArchive.Restore(archive.Snapshot());

        restored.Add(Sample(1, 20, start.AddSeconds(30)));
        Assert.That(restored.Snapshot(start.AddMinutes(11)).Buckets.Single().Values[ResourceTrendMetric.Cpu].Average,
            Is.EqualTo(10));

        restored.Add(Sample(1, 30, start.AddMinutes(11).AddSeconds(1)));
        var averages = restored.Snapshot().Buckets.Select(bucket => bucket.Values[ResourceTrendMetric.Cpu].Average);
        Assert.That(averages, Is.EqualTo(new double?[] { 10, 30 }));
    }

    [TestCase(-8)]
    [TestCase(8)]
    [Category("Integration")]
    public async Task Checkpoint_TransientClockJumpPreservesExistingTrendBuckets(int jumpDays)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json.gz");
        try
        {
            var archive = new ResourceTrendArchive();
            var start = DateTimeOffset.UnixEpoch.AddYears(50);
            archive.Add(Sample(1, 10, start.AddSeconds(1), Stopwatch.Frequency));
            archive.Add(Sample(1, 99, start.AddDays(jumpDays).AddSeconds(2), 2 * Stopwatch.Frequency));
            await ResourceTrendArchive.SaveAsync(path, archive.Snapshot());
            var saved = await ResourceTrendArchive.LoadAsync(path);
            Assert.That(saved.Snapshot().Buckets.Single().Values[ResourceTrendMetric.Cpu].Average, Is.EqualTo(10));

            archive.Add(Sample(1, 30, start.AddSeconds(3), 3 * Stopwatch.Frequency));
            var recovered = archive.Snapshot().Buckets.Single().Values[ResourceTrendMetric.Cpu];
            Assert.That(recovered.ObservedSeconds, Is.EqualTo(2));
            Assert.That(recovered.Average, Is.EqualTo(20));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestCase(-8)]
    [TestCase(8)]
    public void Add_ConfirmedClockChangeResumesRecordingInTheNewTimeRange(int jumpDays)
    {
        var archive = new ResourceTrendArchive();
        var start = DateTimeOffset.UnixEpoch.AddYears(50);
        var newClock = start.AddDays(jumpDays);
        archive.Add(Sample(1, 10, start.AddSeconds(1), Stopwatch.Frequency));
        archive.Add(Sample(1, 20, newClock.AddSeconds(2), 2 * Stopwatch.Frequency));
        archive.Add(Sample(1, 30, newClock.AddSeconds(61), 61 * Stopwatch.Frequency));
        Assert.That(archive.Snapshot().EndUtc, Is.EqualTo(start.AddSeconds(1)));

        archive.Add(Sample(1, 40, newClock.AddSeconds(62), 62 * Stopwatch.Frequency));
        var snapshot = archive.Snapshot();
        Assert.That(snapshot.EndUtc, Is.EqualTo(newClock.AddSeconds(62)));
        var reading = snapshot.Buckets.Single().Values[ResourceTrendMetric.Cpu];
        Assert.That(reading.Maximum, Is.EqualTo(40));
        Assert.That(reading.Break, Is.EqualTo(ResourceTrendBreak.ClockChanged));

        archive.Add(Sample(1, 50, newClock.AddSeconds(121), 121 * Stopwatch.Frequency));
        Assert.That(archive.Snapshot().Buckets[^1].Values[ResourceTrendMetric.Cpu].Average, Is.EqualTo(50));
    }

    [Test]
    [Category("Integration")]
    public async Task SaveAndLoad_RoundTripsAndRejectsCorruptReplacement()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var archive = new ResourceTrendArchive();
            archive.Add(Sample(1, 42));
            await ResourceTrendArchive.SaveAsync(path, archive.Snapshot());
            var saved = await File.ReadAllBytesAsync(path);

            var restored = await ResourceTrendArchive.LoadAsync(path);
            Assert.That(restored.Snapshot().Buckets.Single().Values[ResourceTrendMetric.Cpu].Average, Is.EqualTo(42));

            Assert.That(() => ResourceTrendArchive.SaveAsync(path,
                    new ResourceTrendArchiveState(5, DateTimeOffset.UtcNow, [])).GetAwaiter().GetResult(),
                Throws.TypeOf<InvalidDataException>());
            Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(saved));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Test]
    [Category("Integration")]
    public async Task LoadAndSave_InvalidOrCancelledFiles_PreserveExistingArchive()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var archive = new ResourceTrendArchive();
            archive.Add(Sample(1, 42));
            await ResourceTrendArchive.SaveAsync(path, archive.Snapshot());
            var original = await File.ReadAllBytesAsync(path);

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.That(async () => await ResourceTrendArchive.SaveAsync(path, archive.Snapshot(), cancelled.Token),
                Throws.InstanceOf<OperationCanceledException>());
            Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(original));

            await using (var stream = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                stream.SetLength(ResourceTrendArchive.MaximumFileBytes + 1);
            }

            Assert.ThrowsAsync<InvalidDataException>(async () => await ResourceTrendArchive.LoadAsync(path));
            Assert.ThrowsAsync<InvalidDataException>(async () => await ResourceTrendArchive.ReadBucketsAsync(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Test]
    public void Restore_RejectsUnknownMetricAndImpossibleDuration()
    {
        var value = new ResourceTrendValue(10, 61, 10, 10, "", ResourceTrendBreak.None);
        var state = new ResourceTrendArchiveState(1, DateTimeOffset.UtcNow, [
            new ResourceTrendBucket(DateTimeOffset.UnixEpoch,
                new Dictionary<ResourceTrendMetric, ResourceTrendValue> { [(ResourceTrendMetric)99] = value })
        ]);

        Assert.That(() => ResourceTrendArchive.Restore(state), Throws.TypeOf<InvalidDataException>());
    }

    [TestCase("null-value")]
    [TestCase("device")]
    [TestCase("device-id")]
    [TestCase("device-label")]
    [TestCase("long-device")]
    [TestCase("long-device-id")]
    [TestCase("long-device-label")]
    [TestCase("nan-sum")]
    [TestCase("infinite-duration")]
    [TestCase("nan-minimum")]
    [TestCase("nan-maximum")]
    [TestCase("zero-duration")]
    [TestCase("long-duration")]
    [TestCase("negative-sum")]
    [TestCase("negative-minimum")]
    [TestCase("inverted-range")]
    [TestCase("excessive-sum")]
    [TestCase("excessive-maximum")]
    [TestCase("sum-below-range")]
    [TestCase("sum-above-range")]
    [TestCase("unknown-break")]
    [Category("Integration")]
    public async Task Save_InvalidValuePreservesArchiveAndError(string kind)
    {
        var value = new ResourceTrendValue(10, 1, 10, 10, "device", ResourceTrendBreak.None);
        var invalid = kind switch
        {
            "null-value" => null!,
            "device" => value with { Device = null! },
            "device-id" => value with { DeviceId = null! },
            "device-label" => value with { DeviceLabel = null! },
            "long-device" => value with { Device = new string('x', 257) },
            "long-device-id" => value with { DeviceId = new string('x', 257) },
            "long-device-label" => value with { DeviceLabel = new string('x', 257) },
            "nan-sum" => value with { WeightedSum = double.NaN },
            "infinite-duration" => value with { ObservedSeconds = double.PositiveInfinity },
            "nan-minimum" => value with { Minimum = double.NaN },
            "nan-maximum" => value with { Maximum = double.NaN },
            "zero-duration" => value with { ObservedSeconds = 0 },
            "long-duration" => value with { ObservedSeconds = 60.001 },
            "negative-sum" => value with { WeightedSum = -1 },
            "negative-minimum" => value with { Minimum = -1 },
            "inverted-range" => value with { Maximum = 9 },
            "excessive-sum" => value with { WeightedSum = 6e21 + 1e10 },
            "excessive-maximum" => value with { Maximum = 1e21 },
            "sum-below-range" => value with { WeightedSum = 9.998 },
            "sum-above-range" => value with { WeightedSum = 10.002 },
            "unknown-break" => value with { Break = (ResourceTrendBreak)999 },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var bucket = new ResourceTrendBucket(DateTimeOffset.UnixEpoch,
            new Dictionary<ResourceTrendMetric, ResourceTrendValue> { [ResourceTrendMetric.Receive] = value });
        var state = new ResourceTrendArchiveState(1, DateTimeOffset.UnixEpoch.AddMinutes(1), [bucket]);
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json.gz");
        try
        {
            await ResourceTrendArchive.SaveAsync(path, state);
            var original = await File.ReadAllBytesAsync(path);
            var corrupted = state with
            {
                Buckets =
                [
                    bucket with
                    {
                        Values =
                        new Dictionary<ResourceTrendMetric, ResourceTrendValue>
                            { [ResourceTrendMetric.Receive] = invalid }
                    }
                ]
            };
            Assert.That(() => ResourceTrendArchive.Restore(corrupted),
                Throws.TypeOf<InvalidDataException>().With.Message.EqualTo("Invalid resource trend value."));
            Assert.That(async () => await ResourceTrendArchive.SaveAsync(path, corrupted),
                Throws.TypeOf<InvalidDataException>().With.Message.EqualTo("Invalid resource trend value."));
            Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(original));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestCase(ResourceTrendMetric.Cpu)]
    [TestCase(ResourceTrendMetric.MemoryPercent)]
    [TestCase(ResourceTrendMetric.PrimaryDiskActive)]
    [TestCase(ResourceTrendMetric.SecondaryDiskActive)]
    [TestCase(ResourceTrendMetric.Gpu)]
    public void Restore_PercentageMaximumIsInclusive(ResourceTrendMetric metric)
    {
        var value = new ResourceTrendValue(6000, 60, 100, 100, "device", ResourceTrendBreak.None);
        var state = new ResourceTrendArchiveState(1, DateTimeOffset.UnixEpoch.AddMinutes(1),
        [
            new(DateTimeOffset.UnixEpoch, new Dictionary<ResourceTrendMetric, ResourceTrendValue> { [metric] = value })
        ]);
        Assert.That(ResourceTrendArchive.Restore(state).Snapshot().Buckets.Single().Values[metric].Average,
            Is.EqualTo(100));
        var above = value with { Maximum = double.BitIncrement(100) };
        Assert.That(() => ResourceTrendArchive.Restore(state with
            {
                Buckets =
                [
                    new(DateTimeOffset.UnixEpoch,
                        new Dictionary<ResourceTrendMetric, ResourceTrendValue> { [metric] = above })
                ]
            }),
            Throws.TypeOf<InvalidDataException>().With.Message.EqualTo("Invalid resource trend value."));
    }

    [TestCase("non-utc")]
    [TestCase("unaligned")]
    [TestCase("duplicate")]
    [TestCase("backward")]
    [TestCase("null-values")]
    [TestCase("too-many-values")]
    public void Restore_RejectsMalformedOrUnorderedBuckets(string kind)
    {
        var value = new ResourceTrendValue(10, 1, 10, 10, "", ResourceTrendBreak.None);
        var bucket = new ResourceTrendBucket(DateTimeOffset.UnixEpoch,
            new Dictionary<ResourceTrendMetric, ResourceTrendValue> { [ResourceTrendMetric.Cpu] = value });
        ResourceTrendBucket[] buckets = kind switch
        {
            "non-utc" => [bucket with { StartUtc = bucket.StartUtc.ToOffset(TimeSpan.FromHours(1)) }],
            "unaligned" => [bucket with { StartUtc = bucket.StartUtc.AddSeconds(1) }],
            "duplicate" => [bucket, bucket],
            "backward" => [bucket, bucket with { StartUtc = bucket.StartUtc.AddMinutes(-1) }],
            "null-values" => [bucket with { Values = null! }],
            "too-many-values" =>
            [
                bucket with
                {
                    Values = Enumerable.Range(0, Enum.GetValues<ResourceTrendMetric>().Length + 1)
                        .ToDictionary(i => (ResourceTrendMetric)i, _ => value)
                }
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        Assert.That(() => ResourceTrendArchive.Restore(new(1, DateTimeOffset.UnixEpoch.AddMinutes(1), buckets)),
            Throws.TypeOf<InvalidDataException>().With.Message.EqualTo("Invalid resource trend bucket."));
    }

    [Test]
    [Category("Integration")]
    public async Task Load_RejectsTruncatedAndOverexpandedCompressedFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json.gz");
        try
        {
            await File.WriteAllBytesAsync(path, [0x1f, 0x8b, 0x08]);
            Assert.ThrowsAsync<InvalidDataException>(async () => await ResourceTrendArchive.LoadAsync(path));
            Assert.ThrowsAsync<InvalidDataException>(async () => await ResourceTrendArchive.ReadBucketsAsync(path));

            await using (var output = File.Create(path))
            await using (var compressed = new GZipStream(output, CompressionLevel.SmallestSize))
            {
                var block = new byte[8192];
                for (var remaining = ResourceTrendArchive.MaximumDecodedBytes + 1; remaining > 0;)
                {
                    var count = (int)Math.Min(block.Length, remaining);
                    await compressed.WriteAsync(block.AsMemory(0, count));
                    remaining -= count;
                }
            }

            Assert.ThrowsAsync<InvalidDataException>(async () => await ResourceTrendArchive.LoadAsync(path));
            Assert.ThrowsAsync<InvalidDataException>(async () => await ResourceTrendArchive.ReadBucketsAsync(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Test]
    [Category("Integration")]
    public async Task LoadRejectsTooManyBucketsDuringDeserialization()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json.gz");
        try
        {
            var buckets = string.Join(',', Enumerable.Repeat("{}", ResourceTrendArchive.RetainedMinutes + 1));
            var json = "{\"SchemaVersion\":1,\"Buckets\":[" + buckets + "]}";
            await using (var output = File.Create(path))
            await using (var compressed = new GZipStream(output, CompressionLevel.Fastest))
                await compressed.WriteAsync(System.Text.Encoding.UTF8.GetBytes(json));
            var error = Assert.ThrowsAsync<InvalidDataException>(async () =>
                await ResourceTrendArchive.LoadAsync(path));
            Assert.That(error?.InnerException?.Message, Does.Contain("Archive array exceeds"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void Restore_DeviceChangesInSameMinute_RemainsUnavailableAfterRestartMarker()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(1, 10) with
        {
            Resources = new ResourceSample
                { NetworkId = "old", NetworkName = "Ethernet", ReceiveBytesPerSecond = 100 }
        });
        var restored = ResourceTrendArchive.Restore(archive.Snapshot());
        restored.Add(Sample(1, 20, DateTimeOffset.UnixEpoch.AddSeconds(3)) with
        {
            Resources = new ResourceSample
                { NetworkId = "new", NetworkName = "Ethernet", ReceiveBytesPerSecond = 200 }
        });
        var bucket = restored.Snapshot().Buckets.Single();
        Assert.Multiple(() =>
        {
            Assert.That(bucket.Values[ResourceTrendMetric.Receive].Break,
                Is.EqualTo(ResourceTrendBreak.ResourceChanged));
            Assert.That(bucket.Values[ResourceTrendMetric.Receive].Average, Is.Null);
            Assert.That(bucket.Values[ResourceTrendMetric.Cpu].Average, Is.EqualTo(15));
        });
    }

    private static MonitorSample Sample(double seconds, double cpu, DateTimeOffset? timestamp = null,
        long monotonic = 0)
    {
        return new MonitorSample(timestamp ?? DateTimeOffset.UnixEpoch.AddSeconds(seconds), cpu, [], 0, false,
                monotonic)
            { IntervalSeconds = seconds };
    }
}
