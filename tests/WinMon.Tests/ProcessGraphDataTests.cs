using System.Diagnostics;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;

namespace WinMon.Tests;

[TestFixture]
public sealed class ProcessGraphDataTests
{
    [TestCase(ProcessSort.Cpu, false, 2, 3)]
    [TestCase(ProcessSort.Gpu, false, 20, 40)]
    [TestCase(ProcessSort.Memory, false, 2000, 4000)]
    [TestCase(ProcessSort.Io, false, 200, 400)]
    [TestCase(ProcessSort.Cpu, true, 5, 3)]
    [TestCase(ProcessSort.Gpu, true, 40, 40)]
    [TestCase(ProcessSort.Memory, true, 600, 500)]
    [TestCase(ProcessSort.Io, true, 600, 400)]
    [TestCase(ProcessSort.Threads, false, 10, 20)]
    [TestCase(ProcessSort.Handles, false, 100, 200)]
    [TestCase(ProcessSort.Threads, true, 30, 20)]
    [TestCase(ProcessSort.Handles, true, 300, 200)]
    public void Build_SelectedMetricUsesMatchingValuesAndSharedScale(ProcessSort sort, bool grouped, double first,
        double second)
    {
        var a = new ProcessUsage(1, 100, "a", 2, 2000, 200)
            { PrivateBytes = 100, GpuPercent = 20, ThreadCount = 10, HandleCount = 100 };
        var b = new ProcessUsage(2, 200, "a", 3, 4000, 400)
            { PrivateBytes = 500, GpuPercent = 40, ThreadCount = 20, HandleCount = 200 };
        var c = b with { ProcessId = 3, Name = "c" };
        MonitorSample[] samples = [new(DateTimeOffset.UtcNow, 50, [a, b, c], 0, false, Stopwatch.Frequency)];

        var data = ProcessGraphData.Build(samples, 120, [a, c], grouped, sort);

        Assert.Multiple(() =>
        {
            Assert.That(data[0].Values, Is.EqualTo(new double?[] { first }));
            Assert.That(data[1].Values, Is.EqualTo(new double?[] { second }));
            Assert.That(data[0].Sort, Is.EqualTo(sort));
            Assert.That(data[0].ScaleMaximum, Is.GreaterThan(Math.Max(first, second)));
            Assert.That(data[1].ScaleMaximum, Is.EqualTo(data[0].ScaleMaximum));
        });
    }

    [TestCase(ProcessSort.Gpu, false)]
    [TestCase(ProcessSort.Memory, false)]
    [TestCase(ProcessSort.Io, false)]
    [TestCase(ProcessSort.Gpu, true)]
    [TestCase(ProcessSort.Memory, true)]
    [TestCase(ProcessSort.Io, true)]
    [TestCase(ProcessSort.Threads, false)]
    [TestCase(ProcessSort.Handles, false)]
    [TestCase(ProcessSort.Threads, true)]
    [TestCase(ProcessSort.Handles, true)]
    public void Build_PreservesUnavailableReadingsAndRecordingGaps(ProcessSort sort, bool grouped)
    {
        var now = DateTimeOffset.UtcNow;
        var process = new ProcessUsage(1, now.AddMinutes(-1).ToFileTime(), "a", 1);
        MonitorSample[] samples =
        [
            new(now, 50, [process], 0, false, Stopwatch.Frequency),
            new(now.AddSeconds(1), null, [process], 0, true, Stopwatch.Frequency * 2),
            new(now.AddSeconds(2), 50, [], 0, false, Stopwatch.Frequency * 3) { CompactedProcesses = 1 }
        ];

        var data = ProcessGraphData.Build(samples, 120, [process], grouped, sort)[0];

        Assert.That(data.Values, Is.EqualTo(new double?[] { null, null, sort == ProcessSort.Io ? 0 : null }));
    }

    [Test]
    public void Build_MatchesOriginalLookupAndSharesScaleAcrossRankChangesAndMissingLifetimes()
    {
        var identities = Enumerable.Range(1, 5).Select(i => new ProcessUsage(i, i, $"p{i}", 1)).ToArray();
        var history = Enumerable.Range(1, 200).Select(second => new MonitorSample(
            DateTimeOffset.UtcNow, 50,
            [
                .. Enumerable.Range(1, 30).Where(i => (i + second) % 9 != 0)
                    .Select(i => new ProcessUsage(i, second % 11 == 0 ? i + 1 : i, $"p{i}", i * second % 15 / 10d))
                    .OrderByDescending(p => p.CpuPercent)
            ], 0, second % 17 == 0,
            Stopwatch.Frequency * second)).ToArray();

        var data = ProcessGraphData.Build(history, 120, identities);
        var visible = history.Where(s => CpuGraph.Moment(s) >= 80).ToArray();
        var sharedPeak = identities.SelectMany(identity => visible.Where(s => !s.IsGap).SelectMany(s => s.Processes)
            .Where(p => p.ProcessId == identity.ProcessId && p.CreationTicks == identity.CreationTicks)
            .Select(p => p.CpuPercent)).DefaultIfEmpty().Max();

        for (var row = 0; row < identities.Length; row++)
        {
            var identity = identities[row];
            var expected = visible.Select(s => s.IsGap
                ? (double?)null
                : s.Processes
                    .FirstOrDefault(p => p.ProcessId == identity.ProcessId && p.CreationTicks == identity.CreationTicks)
                    ?.CpuPercent).ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(data[row].Samples, Is.EqualTo(visible));
                Assert.That(data[row].Values, Is.EqualTo(expected));
                Assert.That(data[row].ScaleMaximum,
                    Is.EqualTo(Math.Clamp(Math.Ceiling(sharedPeak * 11) / 10, 0.1, 100)));
            });
        }

        Assert.That(data[0].Samples, Is.SameAs(data[1].Samples));
    }

    [TestCase(false, ProcessSort.Cpu)]
    [TestCase(false, ProcessSort.Memory)]
    [TestCase(true, ProcessSort.Cpu)]
    [TestCase(true, ProcessSort.Gpu)]
    public void Build_ReuseAcrossSlidingWindowsMatchesFreshBuild(bool grouped, ProcessSort sort)
    {
        var at = DateTimeOffset.UtcNow;
        // Whole groups drop out of some samples, and starts span the window, so a changed group representative
        // changes which of those samples count as idle.
        var history = Enumerable.Range(1, 200).Select(second => new MonitorSample(at.AddSeconds(second), 50,
        [
            .. Enumerable.Range(1, 30).Where(i => (i + second) % 7 != 0 && (i % 6 + second) % 5 != 0).Select(i =>
                new ProcessUsage(i, at.AddSeconds(150 - i * 5).ToFileTime(), $"p{i % 6}", i * second % 13 / 10d,
                        (ulong)(i * 100))
                    { ImagePath = $"C:\\p{i % 6}.exe", GpuPercent = second % 5 == 0 ? null : i % 4 })
        ], 0, second % 23 == 0, Stopwatch.Frequency * second) { CompactedProcesses = second % 3 }).ToArray();
        var reuse = new ProcessGraphData.Reuse();

        for (var end = 130; end <= history.Length; end++)
        {
            // The live view substitutes a full copy of the newest sample, so it is a new reference next time.
            var window = end % 2 == 0 ? [.. history[..(end - 1)], history[end - 1] with { }] : history[..end];
            // Rows change membership, order and (for groups) representative as the ranking would.
            var rows = window[^1].Processes.OrderByDescending(p => p.CpuPercent).Take(5 + end % 4).ToArray();
            if (grouped) rows = [.. rows.DistinctBy(p => ProcessRanking.GroupKey(p), StringComparer.OrdinalIgnoreCase)];
            var reused = ProcessGraphData.Build(window, 120, rows, grouped, sort, reuse);
            var fresh = ProcessGraphData.Build(window, 120, rows, grouped, sort);
            for (var row = 0; row < rows.Length; row++)
            {
                Assert.That(reused[row].Values, Is.EqualTo(fresh[row].Values), $"end {end}, row {row}");
                Assert.That(reused[row].ScaleMaximum, Is.EqualTo(fresh[row].ScaleMaximum));
            }
        }
    }

    [Test]
    public void Build_HistoricalPrefixExcludesFutureSpikeAndPreservesZeroVersusMissing()
    {
        var process = new ProcessUsage(42, 100, "example", 0);
        MonitorSample[] history = [Sample(1, process), Sample(2), Sample(3, process with { CpuPercent = 90 })];

        var data = ProcessGraphData.Build([.. history.Take(2)], 120, [process])[0];

        Assert.Multiple(() =>
        {
            Assert.That(data.Values, Is.EqualTo(new double?[] { 0, null }));
            Assert.That(data.ScaleMaximum, Is.EqualTo(0.1));
            Assert.That(ProcessGraphData.Build([], 120, [process])[0].Values, Is.Empty);
            Assert.That(ProcessGraphData.Build(history, 120, []), Is.Empty);
        });
        return;

        MonitorSample Sample(int second, params ProcessUsage[] processes)
        {
            return new MonitorSample(DateTimeOffset.UtcNow, 50, processes, 0, false, Stopwatch.Frequency * second);
        }
    }

    [Test]
    public void Build_PreservesUnavailableCpuAndDoesNotCrossLifetimeDomainsDuringCompaction()
    {
        var at = DateTimeOffset.UtcNow;
        var windows = new ProcessUsage(42, at.AddMinutes(-1).ToFileTime(), "windows", 1) { CpuAvailable = false };
        var unix = windows with
        {
            Name = "unix", CpuPercent = 7, CpuAvailable = true,
            LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds
        };
        MonitorSample[] history =
        [
            new(at, 50, [windows, unix], 0, false, Stopwatch.Frequency),
            new(at.AddSeconds(1), 50, [], 0, false, Stopwatch.Frequency * 2) { CompactedProcesses = 1 }
        ];

        var data = ProcessGraphData.Build(history, 60, [windows, unix]);

        Assert.Multiple(() =>
        {
            Assert.That(data[0].Values, Is.EqualTo(new double?[] { null, 0 }));
            Assert.That(data[1].Values, Is.EqualTo(new double?[] { 7, null }));
        });
    }

    [Test]
    public void Build_GroupedPreservesUnavailableCpuAndCountReadings()
    {
        var at = DateTimeOffset.UtcNow;
        var available = new ProcessUsage(1, at.AddMinutes(-1).ToFileTime(), "app", 3)
            { ImagePath = "C:\\app.exe", ThreadCount = 4 };
        var unavailable = available with { ProcessId = 2, CpuAvailable = false, ThreadCount = null };
        var history = new[] { new MonitorSample(at, 50, [available, unavailable], 0, false, Stopwatch.Frequency) };

        var cpu = ProcessGraphData.Build(history, 60, [available], true, ProcessSort.Cpu)[0];
        var threads = ProcessGraphData.Build(history, 60, [available], true, ProcessSort.Threads)[0];

        Assert.Multiple(() =>
        {
            Assert.That(cpu.Values, Is.EqualTo(new double?[] { null }));
            Assert.That(threads.Values, Is.EqualTo(new double?[] { null }));
        });
    }
}