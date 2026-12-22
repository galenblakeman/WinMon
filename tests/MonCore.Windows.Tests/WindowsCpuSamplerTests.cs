using System.ComponentModel;
using System.Diagnostics;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class WindowsCpuSamplerTests
{
    [Test]
    public void Sample_ReusesIdenticalIdleReadingAndReplacesChangedMemory()
    {
        var process = new ProcessCpuTimes(12, 100, "idle", 50, 100, 0, 0);
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1000, 500, [process]), Snapshot(2, 2000, 1000, [process]),
            Snapshot(3, 3000, 1500, [process]), Snapshot(4, 4000, 2000, [process with { WorkingSetBytes = 200 }])));

        _ = sampler.Sample();
        var before = sampler.Sample().Processes.Single();
        var same = sampler.Sample().Processes.Single();
        var changed = sampler.Sample().Processes.Single();

        Assert.Multiple(() =>
        {
            Assert.That(same, Is.SameAs(before));
            Assert.That(before.WorkingSetBytes, Is.EqualTo(100UL));
            Assert.That(changed.WorkingSetBytes, Is.EqualTo(200UL));
        });
    }

    [Test]
    public void Sample_ReusesIdleReadingsWhenSnapshotOrderChanges()
    {
        var first = new ProcessCpuTimes(12, 100, "alpha", 50, ReadBytes: 0, WriteBytes: 0);
        var second = new ProcessCpuTimes(16, 100, "beta", 50, ReadBytes: 0, WriteBytes: 0);
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1000, 500, [first, second]), Snapshot(2, 2000, 1000, [first, second]),
            Snapshot(3, 3000, 1500, [second, first]), Snapshot(4, 4000, 2000, [second, first])));

        _ = sampler.Sample();
        var before = sampler.Sample().Processes;
        var reordered = sampler.Sample().Processes;
        var next = sampler.Sample().Processes;

        Assert.Multiple(() =>
        {
            Assert.That(reordered[0], Is.SameAs(before[0]));
            Assert.That(reordered[1], Is.SameAs(before[1]));
            Assert.That(next[0], Is.SameAs(before[0]));
            Assert.That(next[1], Is.SameAs(before[1]));
        });
    }

    [Test]
    public void Sample_ReplacesIdleReadingWhenExecutableMetadataChanges()
    {
        var process = new ProcessCpuTimes(12, 100, "idle", 50, ReadBytes: 0, WriteBytes: 0, ImagePath: @"C:\idle.exe");
        var version = "1";
        var metadata = new ProcessAppNameProvider(_ => ("Idle", "Product", "Publisher", version, version),
            schedule: RunInline);
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1000, 500, [process]), Snapshot(2, 2000, 1000, [process]),
            Snapshot(3, 3000, 1500, [process]), Snapshot(4, 4000, 2000, [process]),
            Snapshot(5, 5000, 2500, [process])), metadata);

        _ = sampler.Sample();
        _ = sampler.Sample();
        var before = sampler.Sample().Processes.Single();
        version = "2";
        metadata.Invalidate(process.ImagePath);
        Assert.That(sampler.Sample().Processes.Single().FileVersion, Is.Empty);
        var after = sampler.Sample().Processes.Single();

        Assert.Multiple(() =>
        {
            Assert.That(before.FileVersion, Is.EqualTo("1"));
            Assert.That(after.FileVersion, Is.EqualTo("2"));
            Assert.That(after.ProductVersion, Is.EqualTo("2"));
        });
    }

    [Test]
    public async Task Sample_ContinuesWhileMetadataIsBlockedAndDiscardsAnInvalidatedRead()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var work = new List<Task>();
        var reads = 0;
        var path = @"C:\Apps\app.exe";
        var metadata = new ProcessAppNameProvider(_ =>
        {
            if (Interlocked.Increment(ref reads) != 1) return ("New app", "", "", "2", "");
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return ("Old app", "", "", "1", "");
        }, schedule: action =>
        {
            work.Add(Task.Run(action));
            return true;
        });
        var process = new ProcessCpuTimes(12, 100, "app", 50, ReadBytes: 0, WriteBytes: 0, ImagePath: path);
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(Enumerable.Range(1, 6)
            .Select(index => Snapshot(index, index * 1000, index * 500, [process])).ToArray()), metadata);

        try
        {
            _ = sampler.Sample();
            Assert.That(sampler.Sample().Processes.Single().AppName, Is.Empty);
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            metadata.Invalidate(path);
            var whileBlocked = await Task.Run(sampler.Sample).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Multiple(() =>
            {
                Assert.That(whileBlocked.TotalCpuPercent, Is.EqualTo(50));
                Assert.That(whileBlocked.Processes.Single().Name, Is.EqualTo("app"));
                Assert.That(work, Has.Count.EqualTo(1));
            });

            release.Set();
            await work[0].WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(sampler.Sample().Processes.Single().FileVersion, Is.Empty);
            await work[1].WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(sampler.Sample().Processes.Single().FileVersion, Is.EqualTo("2"));
        }
        finally
        {
            release.Set();
            await Task.WhenAll(work).WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Test]
    public void Sample_DoesNotReuseIdleReadingAcrossGapOrUnavailableIo()
    {
        var process = new ProcessCpuTimes(12, 100, "idle", 50, ReadBytes: 10, WriteBytes: 0);
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1000, 500, [process]), Snapshot(2, 2000, 1000, [process]),
            Snapshot(10, 3000, 1500, [process]), Snapshot(11, 4000, 2000, [process]),
            Snapshot(12, 5000, 2500, [process with { ReadBytes = 0, WriteBytes = 20 }])));

        _ = sampler.Sample();
        var before = sampler.Sample().Processes.Single();
        var gap = sampler.Sample();
        var recovered = sampler.Sample().Processes.Single();
        var reset = sampler.Sample().Processes.Single();

        Assert.Multiple(() =>
        {
            Assert.That(gap.IsGap, Is.True);
            Assert.That(recovered, Is.EqualTo(before).And.Not.SameAs(before));
            Assert.That(reset.IoBytesPerSecond, Is.Null);
            Assert.That(reset.ReadIoBytesPerSecond, Is.Null);
            Assert.That(reset.WriteIoBytesPerSecond, Is.EqualTo(20));
        });
    }

    [Test]
    public void Sample_RecordsReadAndWriteRatesAndPreservesTheirTotal()
    {
        var process = new ProcessCpuTimes(12, 100, "app", 50, ReadBytes: 100, WriteBytes: 200);
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1000, 500, [process]),
            Snapshot(3, 2000, 1000, [process with { ReadBytes = 500, WriteBytes = 260 }])));

        _ = sampler.Sample();
        var result = sampler.Sample().Processes.Single();
        Assert.Multiple(() =>
        {
            Assert.That(result.ReadIoBytesPerSecond, Is.EqualTo(200));
            Assert.That(result.WriteIoBytesPerSecond, Is.EqualTo(30));
            Assert.That(result.IoBytesPerSecond, Is.EqualTo(230));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    [NUnit.Framework.Category("Integration")]
    public void Provider_CapturesLogicalProcessorCounters(bool includeProcesses)
    {
        var snapshot = new WindowsCpuSnapshotProvider(includeProcesses).Capture();

        Assert.That(snapshot.LogicalProcessorTimes, Is.Not.Null.And.Not.Empty);
        Assert.That(snapshot.LogicalProcessorTimes!.All(times => times.TotalTicks >= times.IdleTicks), Is.True);
        Assert.That(snapshot.Processes.Count > 0, Is.EqualTo(includeProcesses));
    }

    [Test]
    public void Sample_ReusesMetadataWhenActivePathsExceedTheCacheLimit()
    {
        var reads = 0;
        var metadata = new ProcessAppNameProvider(path =>
        {
            reads++;
            return (path, "", "", "", "");
        }, schedule: RunInline);
        var processes = Enumerable.Range(1, 1025)
            .Select(i => new ProcessCpuTimes(i, i, "app", 50, ReadBytes: 0, WriteBytes: 0,
                ImagePath: $@"C:\Apps\p{i}.exe")).ToArray();
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(Enumerable.Range(1, 8)
            .Select(index => Snapshot(index, index * 1000, index * 100, processes)).ToArray()), metadata);

        while (reads < processes.Length) sampler.Sample();
        var first = sampler.Sample();
        var next = sampler.Sample();

        Assert.That(reads, Is.EqualTo(processes.Length));
        Assert.That(next.Processes, Has.Count.EqualTo(processes.Length));
        Assert.That(next.Processes[0], Is.SameAs(first.Processes[0]));
    }

    [Test]
    public void Sample_RecordsWindowClassificationChangesWithoutChangingEarlierSamples()
    {
        var process = new ProcessCpuTimes(10, 100, "app", 50) { HasAppWindow = true, HasHadAppWindow = true };
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100, [process]),
            Snapshot(2, 2_000, 200, [process]),
            Snapshot(3, 3_000, 300, [process with { HasAppWindow = false }])));
        _ = sampler.Sample();
        var app = sampler.Sample();
        var background = sampler.Sample();
        Assert.Multiple(() =>
        {
            Assert.That(app.Processes.Single().HasAppWindow, Is.True);
            Assert.That(background.Processes.Single().HasAppWindow, Is.False);
            Assert.That(background.Processes.Single().HasHadAppWindow, Is.True);
        });
    }

    [Test]
    public void Sample_RecordsAFreezeOfAnIdleAppWithoutChangingEarlierSamples()
    {
        // An idle process with unchanged details reuses its last row, which must not hide the change.
        var process = new ProcessCpuTimes(10, 100, "app", 50) { HasAppWindow = true, HasHadAppWindow = true };
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100, [process]),
            Snapshot(2, 2_000, 200, [process]),
            Snapshot(3, 3_000, 300, [process with { NotResponding = true }]),
            Snapshot(4, 4_000, 400, [process])));
        _ = sampler.Sample();
        var samples = new[] { sampler.Sample(), sampler.Sample(), sampler.Sample() };
        Assert.That(samples.Select(sample => sample.Processes.Single().NotResponding),
            Is.EqualTo(new[] { false, true, false }));
    }

    [Test]
    public void Sample_CarriesExecutableAppNamesIntoSearchableRows()
    {
        var path = typeof(WindowsCpuSampler).Assembly.Location;
        var info = FileVersionInfo.GetVersionInfo(path);
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100, [new ProcessCpuTimes(10, 100, "unrelated", 50, ImagePath: path)]),
            Snapshot(2, 2_000, 200, [new ProcessCpuTimes(10, 100, "unrelated", 50, ImagePath: path)]),
            Snapshot(3, 3_000, 300, [new ProcessCpuTimes(10, 100, "unrelated", 50, ImagePath: path)])),
            new ProcessAppNameProvider(schedule: RunInline));
        _ = sampler.Sample();
        _ = sampler.Sample();
        var sample = sampler.Sample();
        var rows = ProcessRanking.Rank([sample], includeInactive: true).Processes;
        Assert.Multiple(() =>
        {
            Assert.That(sample.Processes.Single().AppName, Is.EqualTo(info.FileDescription?.Trim()));
            Assert.That(sample.Processes.Single().ProductName, Is.EqualTo(info.ProductName?.Trim() ?? ""));
            Assert.That(sample.Processes.Single().FileVersion, Is.EqualTo(info.FileVersion?.Trim() ?? ""));
            Assert.That(sample.Processes.Single().ProductVersion, Is.EqualTo(info.ProductVersion?.Trim() ?? ""));
            Assert.That(rows.Single().FileVersion, Is.EqualTo(info.FileVersion?.Trim() ?? ""));
            Assert.That(rows.Single().ProductVersion, Is.EqualTo(info.ProductVersion?.Trim() ?? ""));
            Assert.That(sample.Processes.Single().Publisher, Is.EqualTo(info.CompanyName?.Trim() ?? ""));
            Assert.That(ProcessSearch.Filter(rows, info.FileDescription!), Is.EqualTo(rows));
            Assert.That(rows.Single().CpuPercent, Is.Zero);
        });
    }

    [Test]
    public void Sample_FirstObservation_ReturnsGapWithoutPercentages()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(Snapshot(1, 100, 50, [])));

        var sample = sampler.Sample();

        Assert.Multiple(() =>
        {
            Assert.That(sample.IsGap, Is.True);
            Assert.That(sample.TotalCpuPercent, Is.Null);
            Assert.That(sample.Processes, Is.Empty);
        });
    }

    [Test]
    public void Sample_IntervalAmountsReproduceTheProcessCpuDeltaExactly()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 2_000, 600, [new ProcessCpuTimes(10, 100, "alpha", 200)]),
            Snapshot(3, 3_000, 700, [new ProcessCpuTimes(10, 100, "alpha", 450)]),
            Snapshot(20, 4_000, 800, [new ProcessCpuTimes(10, 100, "alpha", 700)])));

        var baseline = sampler.Sample();
        var interval = sampler.Sample();
        var gap = sampler.Sample();

        Assert.Multiple(() =>
        {
            Assert.That(interval.IntervalSeconds, Is.EqualTo(2));
            Assert.That(interval.IntervalCpuTicks, Is.EqualTo(1_000));
            Assert.That(interval.Processes.Single().CpuPercent / 100 * interval.IntervalCpuTicks,
                Is.EqualTo(250).Within(1e-9), "The process's own tick delta.");
            Assert.That(interval.TotalCpuPercent / 100 * interval.IntervalCpuTicks, Is.EqualTo(900).Within(1e-9));
            Assert.That(baseline.IntervalSeconds, Is.Zero);
            Assert.That(baseline.IntervalCpuTicks, Is.Zero);
            Assert.That(gap.IsGap, Is.True, "Seventeen seconds exceeds the gap threshold.");
            Assert.That(gap.IntervalCpuTicks, Is.Zero);
        });
    }

    [Test]
    public void Sample_ValidDeltas_NormalizesTotalAndProcessUsageToMachineCapacity()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 2_000, 600, [new ProcessCpuTimes(10, 100, "alpha", 200)]),
            Snapshot(2, 3_000, 700, [new ProcessCpuTimes(10, 100, "alpha", 450)])));

        _ = sampler.Sample();
        var sample = sampler.Sample();

        Assert.Multiple(() =>
        {
            Assert.That(sample.IsGap, Is.False);
            Assert.That(sample.TotalCpuPercent, Is.EqualTo(90d));
            Assert.That(sample.Processes, Has.Count.EqualTo(1));
            Assert.That(sample.Processes[0], Is.EqualTo(new ProcessUsage(10, 100, "alpha", 25d)));
        });
    }

    [Test]
    public void Sample_RecordsEachLogicalProcessorOnTheSameFixedScale()
    {
        var first = Snapshot(1, 1_000, 100, []) with
        {
            LogicalProcessorTimes = [new SystemCpuTimes(20, 500, 0), new SystemCpuTimes(60, 500, 0)]
        };
        var second = Snapshot(2, 2_000, 200, []) with
        {
            LogicalProcessorTimes = [new SystemCpuTimes(40, 1_000, 0), new SystemCpuTimes(260, 1_000, 0)]
        };
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(first, second));

        _ = sampler.Sample();
        var sample = sampler.Sample();

        Assert.That(sample.LogicalProcessorPercents, Is.EqualTo(new double?[] { 96, 60 }));
    }

    [Test]
    public void Sample_LeavesOnlyTheInvalidLogicalProcessorBlank()
    {
        var first = Snapshot(1, 1_000, 100, []) with
        {
            LogicalProcessorTimes = [new SystemCpuTimes(20, 500, 0), new SystemCpuTimes(60, 500, 0)]
        };
        var second = Snapshot(2, 2_000, 200, []) with
        {
            LogicalProcessorTimes = [new SystemCpuTimes(40, 1_000, 0), new SystemCpuTimes(40, 1_000, 0)]
        };
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(first, second));

        _ = sampler.Sample();
        var sample = sampler.Sample();

        Assert.That(sample.LogicalProcessorPercents, Is.EqualTo(new double?[] { 96, null }));
    }

    [Test]
    public void Sample_LogicalProcessorTopologyChange_RebaselinesEveryProcessor()
    {
        var first = Snapshot(1, 1_000, 100, []) with
        {
            LogicalProcessorTimes = [new SystemCpuTimes(20, 500, 0)]
        };
        var second = Snapshot(2, 2_000, 200, []) with
        {
            LogicalProcessorTimes = [new SystemCpuTimes(40, 1_000, 0), new SystemCpuTimes(200, 1_000, 0)]
        };
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(first, second));

        _ = sampler.Sample();
        var sample = sampler.Sample();

        Assert.That(sample.LogicalProcessorPercents, Is.EqualTo(new double?[] { null, null }));
    }

    [Test]
    public void Sample_KernelBusyExcludesIdleAndComplementsUserTime()
    {
        var first = Snapshot(1, 1_000, 200, []) with
        {
            SystemTimes = new SystemCpuTimes(200, 700, 300)
        };
        var second = Snapshot(2, 2_000, 300, []) with
        {
            SystemTimes = new SystemCpuTimes(300, 1_300, 700)
        };
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(first, second));
        _ = sampler.Sample();
        var sample = sampler.Sample();
        Assert.Multiple(() =>
        {
            Assert.That(sample.TotalCpuPercent, Is.EqualTo(90));
            Assert.That(sample.Resources.CpuKernelPercent, Is.EqualTo(50));
            Assert.That(sample.TotalCpuPercent - sample.Resources.CpuKernelPercent, Is.EqualTo(40));
        });
    }

    [Test]
    public void Sample_ReusedProcessId_DoesNotAttributePriorLifetimeCpu()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100, [new ProcessCpuTimes(22, 100, "old", 500)]),
            Snapshot(2, 2_000, 200, [new ProcessCpuTimes(22, 200, "new", 900)])));

        _ = sampler.Sample();
        var sample = sampler.Sample();

        Assert.That(sample.Processes, Is.Empty);
    }

    [Test]
    public void Sample_ProcessCounterRegression_OmitsUnreliableProcess()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100, [new ProcessCpuTimes(22, 100, "alpha", 500)]),
            Snapshot(2, 2_000, 200, [new ProcessCpuTimes(22, 100, "alpha", 400)])));

        _ = sampler.Sample();
        var sample = sampler.Sample();

        Assert.That(sample.Processes, Is.Empty);
    }

    [Test]
    public void Sample_LongMonotonicDelay_ReturnsGapAndResetsProcessBaselines()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100, [new ProcessCpuTimes(22, 100, "alpha", 50)]),
            Snapshot(7, 7_000, 700, [new ProcessCpuTimes(22, 100, "alpha", 500)]),
            Snapshot(8, 8_000, 800, [new ProcessCpuTimes(22, 100, "alpha", 600)])));

        _ = sampler.Sample();
        var gap = sampler.Sample();
        var resumed = sampler.Sample();

        Assert.Multiple(() =>
        {
            Assert.That(gap.IsGap, Is.True);
            Assert.That(gap.TotalCpuPercent, Is.Null);
            Assert.That(resumed.IsGap, Is.False);
            Assert.That(resumed.Processes[0].CpuPercent, Is.EqualTo(10d));
        });
    }

    [Test]
    public void Reset_NextSample_ReturnsGap()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100, []),
            Snapshot(2, 2_000, 200, []),
            Snapshot(3, 3_000, 300, [])));

        _ = sampler.Sample();
        _ = sampler.Sample();
        sampler.Reset();
        var sample = sampler.Sample();

        Assert.That(sample.IsGap, Is.True);
        Assert.That(sample.TotalCpuPercent, Is.Null);
    }

    [Test]
    public void Sample_ProviderFails_PropagatesFailure()
    {
        using var sampler = new WindowsCpuSampler(new ThrowingSnapshotProvider());

        Assert.That(() => sampler.Sample(), Throws.TypeOf<Win32Exception>());
    }

    [Test]
    public void Sample_ProcessesAreOrderedByCpuThenNameThenProcessId()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100,
            [
                new ProcessCpuTimes(2, 1, "Beta", 100),
                new ProcessCpuTimes(1, 1, "alpha", 100),
                new ProcessCpuTimes(3, 1, "alpha", 100)
            ]),
            Snapshot(2, 2_000, 200,
            [
                new ProcessCpuTimes(2, 1, "Beta", 300),
                new ProcessCpuTimes(1, 1, "alpha", 300),
                new ProcessCpuTimes(3, 1, "alpha", 300)
            ])));

        _ = sampler.Sample();
        var sample = sampler.Sample();

        Assert.That(sample.Processes.Select(process => process.ProcessId), Is.EqualTo([1, 3, 2]));
    }

    [Test]
    public void Sample_ObservesUnavailableProcessCount()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(Snapshot(1, 1_000, 100, [], 4)));

        var sample = sampler.Sample();

        Assert.That(sample.UnavailableProcesses, Is.EqualTo(4));
    }

    [Test]
    public void Sample_Disposed_RejectsFurtherCollection()
    {
        var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider());
        sampler.Dispose();

        Assert.That(() => sampler.Sample(), Throws.TypeOf<ObjectDisposedException>());
        Assert.That(() => sampler.Reset(), Throws.TypeOf<ObjectDisposedException>());
    }

    [Test]
    public void Sample_ProcessExitsAndAnotherStarts_DoesNotInventUsage()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100, [new ProcessCpuTimes(22, 100, "exited", 500)]),
            Snapshot(2, 2_000, 200, [new ProcessCpuTimes(33, 200, "new", 900)])));
        _ = sampler.Sample();

        Assert.That(sampler.Sample().Processes, Is.Empty);
    }

    [Test]
    public void Sample_RefreshesCachedMetadataWhenTheExecutableRelaunches()
    {
        var original = new ProcessCpuTimes(22, 100, "app", 0) { ImagePath = @"C:\Apps\app.exe" };
        var replacement = original with { CreationTicks = 200 };
        var version = "1.0";
        var reads = 0;
        var metadata = new ProcessAppNameProvider(_ =>
        {
            reads++;
            return ("App", "", "", version, "");
        }, schedule: RunInline);
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1000, 100, [original]), Snapshot(2, 2000, 200, [original]),
            Snapshot(3, 3000, 300, [original]), Snapshot(4, 4000, 400, [replacement]),
            Snapshot(5, 5000, 500, [replacement]), Snapshot(6, 6000, 600, [replacement]),
            Snapshot(7, 7000, 700, [replacement])), metadata);

        _ = sampler.Sample();
        _ = sampler.Sample();
        var before = sampler.Sample().Processes.Single();
        version = "2.0";
        Assert.That(sampler.Sample().Processes, Is.Empty);
        Assert.That(sampler.Sample().Processes.Single().FileVersion, Is.Empty);
        var after = sampler.Sample().Processes.Single();
        Assert.Multiple(() =>
        {
            Assert.That(before.FileVersion, Is.EqualTo("1.0"));
            Assert.That(after.CreationTicks, Is.EqualTo(200));
            Assert.That(after.FileVersion, Is.EqualTo("2.0"));
            Assert.That(sampler.Sample().Processes.Single().FileVersion, Is.EqualTo("2.0"));
            Assert.That(reads, Is.EqualTo(2));
        });
    }

    [Test]
    public void ExecutableMetadataRetriesATransientReadFailureAfterTheRetryInterval()
    {
        var clock = new MetadataClock();
        var reads = 0;
        var metadata = new ProcessAppNameProvider(_ =>
        {
            if (++reads == 1) throw new IOException("Temporary read failure.");
            return ("App", "", "", "2.0", "");
        }, clock, RunInline);

        Assert.That(metadata.Get("app.exe").FileVersion, Is.Empty);
        metadata.EndSample();
        metadata.BeginSample();
        clock.Timestamp += 30 * clock.TimestampFrequency - 1;
        Assert.That(metadata.Get("app.exe").FileVersion, Is.Empty);
        Assert.That(reads, Is.EqualTo(1));
        clock.Timestamp++;
        Assert.That(metadata.Get("app.exe").FileVersion, Is.Empty);
        metadata.EndSample();
        metadata.BeginSample();
        Assert.That(metadata.Get("app.exe").FileVersion, Is.EqualTo("2.0"));
        Assert.That(reads, Is.EqualTo(2));
    }

    private static bool RunInline(Action action)
    {
        action();
        return true;
    }

    private sealed class MetadataClock : TimeProvider
    {
        public long Timestamp { get; set; }

        public override long GetTimestamp()
        {
            return Timestamp;
        }
    }

    [Test]
    public void Sample_EqualSystemCounters_ReturnsUnavailableGap()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100, []), Snapshot(2, 1_000, 100, [])));
        _ = sampler.Sample();
        var result = sampler.Sample();

        Assert.That(result.IsGap, Is.True);
        Assert.That(result.TotalCpuPercent, Is.Null);
    }

    [Test]
    public void Sample_IdleCounterRegresses_ReturnsGapInsteadOfFabricatedSaturation()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 200, []), Snapshot(2, 2_000, 100, [])));
        _ = sampler.Sample();
        var result = sampler.Sample();

        Assert.That(result.IsGap, Is.True);
        Assert.That(result.TotalCpuPercent, Is.Null);
    }

    [Test]
    public void Sample_HandleTotalCountsEveryProcessOnce_IncludingGapSamplesAndNewProcesses()
    {
        // GetPerformanceInfo counts System's handles twice; this total counts System once, like Task Manager.
        var system = new ProcessCpuTimes(4, 4, "System", 0) { HandleCount = 10_572 };
        var explorer = new ProcessCpuTimes(100, 1, "explorer", 0) { HandleCount = 3_000 };
        var started = new ProcessCpuTimes(200, 2, "new", 0) { HandleCount = 400 };
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100, [system, explorer]),
            Snapshot(2, 2_000, 200, [system, explorer, started])));
        var gap = sampler.Sample();
        var next = sampler.Sample();
        Assert.Multiple(() =>
        {
            Assert.That(gap.IsGap, Is.True);
            Assert.That(gap.Resources.HandleCount, Is.EqualTo(13_572));
            // The new process has no CPU baseline yet, so it is not a row, but its handles still count.
            Assert.That(next.Processes.Select(process => process.ProcessId), Does.Not.Contain(200));
            Assert.That(next.Resources.HandleCount, Is.EqualTo(13_972));
        });
    }

    [Test]
    public void HandleTotal_IsUnavailableWhenSnapshotIsIncomplete()
    {
        var counted = new ProcessCpuTimes(10, 1, "app", 0) { HandleCount = 100 };
        Assert.Multiple(() =>
        {
            Assert.That(WindowsCpuSampler.HandleTotal(Snapshot(1, 1_000, 100, [counted], 1)),
                Is.Null);
            Assert.That(
                WindowsCpuSampler.HandleTotal(Snapshot(1, 1_000, 100, [counted, counted with { HandleCount = null }])),
                Is.Null);
            Assert.That(WindowsCpuSampler.HandleTotal(Snapshot(1, 1_000, 100, [])), Is.Null);
        });
    }

    [Test]
    public void Sample_CarriesTheNativeParentPidIntoUsageForServiceTreeAttribution()
    {
        using var sampler = new WindowsCpuSampler(new SequenceSnapshotProvider(
            Snapshot(1, 1_000, 100, [new ProcessCpuTimes(10, 100, "host", 100),
                new ProcessCpuTimes(11, 110, "worker", 100) { ParentProcessId = 10 }]),
            Snapshot(2, 2_000, 200, [new ProcessCpuTimes(10, 100, "host", 200),
                new ProcessCpuTimes(11, 110, "worker", 200) { ParentProcessId = 10 }])));

        _ = sampler.Sample();
        var sample = sampler.Sample();

        Assert.That(sample.Processes.Single(p => p.ProcessId == 11).ParentProcessId, Is.EqualTo(10));
    }

    private static CpuSnapshot Snapshot(
        long seconds,
        long totalTicks,
        long idleTicks,
        IReadOnlyList<ProcessCpuTimes> processes,
        int unavailableProcesses = 0)
    {
        return new CpuSnapshot(
            DateTimeOffset.UnixEpoch.AddSeconds(seconds),
            seconds * Stopwatch.Frequency,
            new SystemCpuTimes(idleTicks, totalTicks, 0),
            processes,
            unavailableProcesses);
    }

    private sealed class SequenceSnapshotProvider(params CpuSnapshot[] snapshots) : ICpuSnapshotProvider
    {
        private readonly Queue<CpuSnapshot> snapshots = new(snapshots);

        public CpuSnapshot Capture()
        {
            return snapshots.Dequeue();
        }
    }

    private sealed class ThrowingSnapshotProvider : ICpuSnapshotProvider
    {
        public CpuSnapshot Capture()
        {
            throw new Win32Exception();
        }
    }
}
