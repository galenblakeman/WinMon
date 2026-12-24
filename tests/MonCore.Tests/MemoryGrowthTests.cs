using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

public sealed class MemoryGrowthTests
{
    private const long MiB = 1024 * 1024;
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static MonitorSample Sample(DateTimeOffset time, params ProcessUsage[] processes) =>
        new(time, 10, processes, 0) { IntervalSeconds = 1, IntervalCpuTicks = 10_000_000 };

    private static ProcessUsage Process(long mebibytes, int id = 1) =>
        new(id, id, "app" + id, 1) { AppName = "App " + id, PrivateBytes = (ulong)(mebibytes * MiB) };

    /// <summary>One reading per hour, with a last reading that opens the hour in progress.</summary>
    private static MemoryGrowth Hourly(int hours, Func<int, long> mebibytes)
    {
        var growth = new MemoryGrowth();
        for (var hour = 0; hour <= hours; hour++) growth.Observe(Sample(Start.AddHours(hour), Process(mebibytes(hour))));
        return growth;
    }

    [Test]
    public void SteadyGrowthIsReportedWithItsSizeAndPeriod()
    {
        var grower = Hourly(31, hour => 400 + hour * 20).Growers.Single();
        // Hours 1–30 count: medians at hours 6 and 26, and the thirds' middles are hours 6 and 26.
        Assert.That(grower, Is.EqualTo(new MemoryGrower(1, "app1", "App 1", 520 * MiB, 920 * MiB, 20)));
    }

    [TestCase("flat")]
    [TestCase("jump")]
    [TestCase("small")]
    [TestCase("proportionally small")]
    [TestCase("returns")]
    [TestCase("startup")]
    public void OtherPatternsAreNotGrowth(string pattern)
    {
        var growth = Hourly(48, hour => pattern switch
        {
            "jump" => hour < 25 ? 400 : 3_000,
            "small" => 40 + hour,
            "proportionally small" => 4_000 + hour * 10,
            "returns" => hour % 12 == 0 ? 400 : 400 + hour * 20,
            "startup" => hour == 0 ? 20 : 900,
            _ => 900
        });
        Assert.That(growth.Growers, Is.Empty);
    }

    [Test]
    public void PeaksFreedWithinTheHourDoNotCount()
    {
        var growth = new MemoryGrowth();
        for (var minute = 0; minute <= 30 * 60; minute++)
            growth.Observe(Sample(Start.AddMinutes(minute), Process(400 + minute % 30 * (1 + minute / 60))));
        Assert.That(growth.Growers, Is.Empty);
    }

    [Test]
    public void GrowthAfterSteadyDaysIsFoundInTheRecentHours()
    {
        Assert.That(Hourly(144, hour => 500 + Math.Max(0, hour - 118) * 30).Growers, Has.Count.EqualTo(1));
    }

    [Test]
    public void GrowthNeedsEnoughCompletedHours()
    {
        Assert.That(Hourly(MemoryGrowth.MinimumHours, hour => 400 + hour * 50).Growers, Is.Empty);
        Assert.That(Hourly(MemoryGrowth.MinimumHours + 1, hour => 400 + hour * 50).Growers, Has.Count.EqualTo(1));
    }

    [Test]
    public void OnlyRepeatedAbsenceFromValidSamplesForgetsAProcess()
    {
        var growth = Hourly(30, hour => 400 + hour * 20);
        var end = Start.AddHours(30);
        for (var minute = 1; minute <= 10; minute++)
            growth.Observe(new MonitorSample(end.AddMinutes(minute), null, [], 0, true));
        for (var minute = 11; minute <= 14; minute++) growth.Observe(Sample(end.AddMinutes(minute)));
        Assert.That(growth.Growers, Has.Count.EqualTo(1));
        growth.Observe(Sample(end.AddMinutes(15)));
        Assert.That(growth.Growers, Is.Empty);
        Assert.That(growth.Export().Processes, Is.Empty);
    }

    [Test]
    public void AClockSetBackDropsHoursThatHaveNotHappened()
    {
        var growth = Hourly(3, _ => 100);
        growth.Observe(Sample(Start.AddYears(1), Process(100)));
        growth.Observe(Sample(Start.AddHours(4), Process(100)));
        var hours = growth.Export().Processes.Single().Hours.Select(low => low.Hour).ToArray();
        Assert.That(hours, Is.EqualTo(Enumerable.Range(hours[0], 5)));
    }

    [Test]
    public void OnlyTheNewestWeekOfHoursIsKept()
    {
        var hours = Hourly(MemoryGrowth.RetainedHours + 5, hour => 1_000 + hour).Export().Processes.Single().Hours;
        Assert.That(hours, Has.Length.EqualTo(MemoryGrowth.RetainedHours));
        Assert.That(hours[^1].Bytes, Is.EqualTo((1_000 + MemoryGrowth.RetainedHours + 5) * MiB));
    }

    [Test]
    public void RestoredGrowthCountsOnlyOnceTheProcessIsSeen()
    {
        var saved = Hourly(20, hour => 400 + hour * 50).Export();
        var running = MemoryGrowth.Restore(saved);
        var exited = MemoryGrowth.Restore(saved);
        Assert.That(running.Growers, Is.Empty);
        running.Observe(Sample(Start.AddHours(20), Process(1400)));
        exited.Observe(Sample(Start.AddHours(20), Process(100, 2)));
        Assert.Multiple(() =>
        {
            Assert.That(running.Growers, Has.Count.EqualTo(1));
            Assert.That(exited.Growers, Is.Empty);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task SavedHoursContinueAfterARestart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"memory-growth-{Guid.NewGuid():N}.json.gz");
        try
        {
            await MemoryGrowth.SaveAsync(path, Hourly(8, hour => 400 + hour * 50).Export());
            var restored = await MemoryGrowth.LoadAsync(path, CancellationToken.None);
            Assert.That(restored.Growers, Is.Empty);
            for (var hour = 9; hour <= 20; hour++)
                restored.Observe(Sample(Start.AddHours(hour), Process(400 + hour * 50)));
            Assert.That(restored.Growers.Single().AppName, Is.EqualTo("App 1"));

            await File.WriteAllTextAsync(path, "damaged");
            Assert.That(async () => await MemoryGrowth.LoadAsync(path, CancellationToken.None),
                Throws.InstanceOf<InvalidDataException>());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestCase("version")]
    [TestCase("order")]
    [TestCase("bytes")]
    [TestCase("duplicate")]
    [TestCase("too many hours")]
    [TestCase("missing hours")]
    public void InvalidSavedStatesAreRejected(string problem)
    {
        MemoryGrowth.SavedProcess Saved(params MemoryGrowth.HourlyLow[] hours) =>
            new(1, 1, ProcessLifetimeIdentity.WindowsFileTime, "app", "", hours);
        var state = problem switch
        {
            "version" => new MemoryGrowth.State(2, []),
            "order" => new MemoryGrowth.State(1, [Saved(new(2, 1), new(1, 1))]),
            "bytes" => new MemoryGrowth.State(1, [Saved(new MemoryGrowth.HourlyLow(1, -1))]),
            "duplicate" => new MemoryGrowth.State(1, [Saved(), Saved()]),
            "missing hours" => new MemoryGrowth.State(1, [Saved() with { Hours = null! }]),
            _ => new MemoryGrowth.State(1,
                [Saved([.. Enumerable.Range(0, 169).Select(hour => new MemoryGrowth.HourlyLow(hour, 1))])])
        };
        Assert.That(() => MemoryGrowth.Restore(state), Throws.InstanceOf<InvalidDataException>());
    }
}
