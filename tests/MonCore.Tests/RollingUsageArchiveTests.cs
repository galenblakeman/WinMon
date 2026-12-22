using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

public sealed class RollingUsageArchiveTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    [Test]
    [Category("Integration")]
    public async Task FullDaySurvivesCheckpointAndIncludesAppsOutsideDetailedHistory()
    {
        var detailed = new UsageHistory(120);
        var rolling = new RollingUsageArchive();
        var now = Start.AddDays(1).AddMinutes(1);
        for (var minute = 0; minute <= 1441; minute++)
        {
            var end = Start.AddMinutes(minute);
            var name = minute switch { <= 1 => "Expired", 2 => "EarlyApp", _ => "LaterApp" };
            detailed.Add(Sample(end, name));
            rolling.Capture(detailed, end);
        }

        var path = Path.Combine(Path.GetTempPath(), $"rolling-usage-{Guid.NewGuid():N}.json.gz");
        try
        {
            await RollingUsageArchive.SaveAsync(path, rolling.Export());
            var restored = await RollingUsageArchive.LoadAsync(path, CancellationToken.None);
            restored.Capture(detailed, now.AddSeconds(20));
            var window = restored.Query(now.AddSeconds(20))!;
            Assert.Multiple(() =>
            {
                Assert.That(window.Complete, Is.True);
                Assert.That(window.Since, Is.EqualTo(now.AddHours(-24)));
                Assert.That(window.Latest, Is.EqualTo(now));
                Assert.That(window.Apps.Select(app => app.Name), Is.EquivalentTo(new[] { "EarlyApp", "LaterApp" }));
                Assert.That(window.Apps.Single(app => app.Name == "EarlyApp").CpuTicks, Is.EqualTo(300_000_000));
                Assert.That(window.Apps.Sum(app => app.CpuTicks), Is.EqualTo(1440 * 300_000_000L));
                Assert.That(restored.Query(now.AddHours(24)), Is.Null);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void SampleCrossingMinuteBoundaryIsSplitWithoutDoubleCounting()
    {
        var detailed = new UsageHistory();
        var rolling = new RollingUsageArchive();
        detailed.Add(Sample(Start.AddSeconds(90), "SpanningApp"));
        detailed.Add(Sample(Start.AddSeconds(120), "NextApp") with
            { IntervalSeconds = 30, IntervalCpuTicks = TimeSpan.TicksPerSecond * 30 });
        rolling.Capture(detailed, Start.AddSeconds(120));
        var state = rolling.Export();
        Assert.Multiple(() =>
        {
            Assert.That(state.Minutes.Select(minute => minute.ObservedSeconds), Is.EqualTo(new[] { 30d, 60d }));
            Assert.That(state.Minutes.Select(minute => minute.Apps.Single(app => app.Name == "SpanningApp").CpuTicks),
                Is.EqualTo(new[] { 150_000_000L, 150_000_000L }));
            var window = rolling.Query(Start.AddSeconds(120))!;
            Assert.That(window.Complete, Is.False);
            var app = window.Apps.Single(app => app.Name == "SpanningApp");
            Assert.That(app.IoBytes, Is.EqualTo(6_000));
            Assert.That(app.GpuSeconds, Is.EqualTo(15));
        });
    }

    [Test]
    [Category("Integration")]
    public async Task Query_MergesRepeatedCaseInsensitiveKeysInOneResult()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rolling-usage-{Guid.NewGuid():N}.json.gz");
        var state = new RollingUsageArchive.State(1, Start.AddMinutes(2),
        [
            new(Start, 60, false, [new("App", "Initial", "Initial app", 10, 1, null)]),
            new(Start.AddMinutes(1), 60, false, [new("app", "Latest", "Latest app", 20, 2, 3)])
        ]);
        try
        {
            await RollingUsageArchive.SaveAsync(path, state);
            var result = (await RollingUsageArchive.LoadAsync(path, CancellationToken.None)).Query(Start.AddMinutes(2), 2)!;
            var app = result.Apps.Single();
            Assert.Multiple(() =>
            {
                Assert.That(app.Key, Is.EqualTo("App"));
                Assert.That((app.Name, app.AppName), Is.EqualTo(("Latest", "Latest app")));
                Assert.That((app.CpuTicks, app.IoBytes, app.GpuSeconds), Is.EqualTo((30L, 3d, (double?)3)));
                Assert.That((result.Complete, result.ObservedSeconds), Is.EqualTo((true, 120d)));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void RepeatedWallClockIntervalsDoNotDoubleCountCoverageOrUsage()
    {
        var detailed = new UsageHistory();
        var rolling = new RollingUsageArchive();
        var first = Sample(Start.AddSeconds(30), "App") with
        {
            IntervalSeconds = 30, IntervalCpuTicks = 30 * TimeSpan.TicksPerSecond,
            MonotonicTimestamp = 30 * System.Diagnostics.Stopwatch.Frequency
        };
        detailed.Add(first);
        detailed.Add(first with { MonotonicTimestamp = 60 * System.Diagnostics.Stopwatch.Frequency });
        // Advance the clock past the minute without an observation covering its second half.
        detailed.Add(first with { Timestamp = Start.AddMinutes(1), IsGap = true, IntervalSeconds = 0,
            MonotonicTimestamp = 90 * System.Diagnostics.Stopwatch.Frequency });
        rolling.Capture(detailed, Start.AddMinutes(1));
        var minute = rolling.Export().Minutes.Single();
        var direct = detailed.QueryRecordedWindow(Start, Start.AddMinutes(1))!;
        Assert.Multiple(() =>
        {
            Assert.That(minute.ObservedSeconds, Is.EqualTo(30));
            Assert.That(minute.Limited, Is.True);
            Assert.That(minute.Apps.Single().CpuTicks, Is.EqualTo(150_000_000));
            Assert.That(rolling.Query(Start.AddMinutes(1), 1)!.Complete, Is.False);
            Assert.That(direct.ObservedSeconds, Is.EqualTo(30));
            Assert.That(direct.Apps.Single().CpuTicks, Is.EqualTo(150_000_000));
            Assert.That(direct.Complete, Is.False);
        });
    }

    [Test]
    public void OverflowRetainsLargestCpuIoAndGpuConsumersRegardlessOfEnumerationOrder()
    {
        var detailed = new UsageHistory();
        var rolling = new RollingUsageArchive();
        ProcessUsage[] apps =
        [
            .. Enumerable.Range(1, 512).Select(i => new ProcessUsage(i, i, $"App{i}", 0.01, IoBytesPerSecond: 1)
                { GpuPercent = 0.01 }),
            new(513, 513, "CpuLeader", 20),
            new(514, 514, "IoLeader", 0, IoBytesPerSecond: 100_000),
            new(515, 515, "GpuLeader", 0) { GpuPercent = 50 }
        ];
        detailed.Add(Sample(Start.AddMinutes(1), "Unused") with { Processes = apps });
        rolling.Capture(detailed, Start.AddMinutes(1));
        var minute = rolling.Export().Minutes.Single();
        Assert.Multiple(() =>
        {
            Assert.That(minute.Apps, Has.Length.EqualTo(512));
            Assert.That(minute.Apps.Select(app => app.Name), Does.Contain("CpuLeader").And.Contain("IoLeader").And.Contain("GpuLeader"));
            Assert.That(minute.Limited, Is.True);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task LoadedArchiveKeepsSavedMinutesWhileTheClockIsBehindThem()
    {
        var detailed = new UsageHistory(120);
        var rolling = new RollingUsageArchive();
        for (var minute = 0; minute <= 30; minute++)
        {
            detailed.Add(Sample(Start.AddMinutes(minute), "App"));
            rolling.Capture(detailed, Start.AddMinutes(minute));
        }

        var path = Path.Combine(Path.GetTempPath(), $"rolling-usage-{Guid.NewGuid():N}.json.gz");
        try
        {
            await RollingUsageArchive.SaveAsync(path, rolling.Export());
            var restored = await RollingUsageArchive.LoadAsync(path, CancellationToken.None);
            restored.Capture(detailed, Start.AddMinutes(10));
            Assert.That(restored.Export().Minutes, Has.Length.EqualTo(rolling.Export().Minutes.Length));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    [Category("Integration")]
    public void LoadReportsMalformedJsonAsInvalidData()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rolling-usage-{Guid.NewGuid():N}.json.gz");
        try
        {
            using (var compressed = new System.IO.Compression.GZipStream(File.Create(path),
                       System.IO.Compression.CompressionLevel.Fastest))
                compressed.Write("{\"Version\":1,"u8);
            Assert.That(() => RollingUsageArchive.LoadAsync(path, CancellationToken.None),
                Throws.InstanceOf<InvalidDataException>());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    [Category("Integration")]
    public async Task LoadRejectsTooManyAppsDuringDeserialization()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rolling-usage-{Guid.NewGuid():N}.json.gz");
        try
        {
            var apps = string.Join(',', Enumerable.Repeat("{}", 513));
            var json = "{\"Version\":1,\"Minutes\":[{\"Apps\":[" + apps + "]}]}";
            await using (var output = File.Create(path))
            await using (var compressed = new System.IO.Compression.GZipStream(output,
                             System.IO.Compression.CompressionLevel.Fastest))
                await compressed.WriteAsync(System.Text.Encoding.UTF8.GetBytes(json));
            var error = Assert.ThrowsAsync<InvalidDataException>(async () =>
                await RollingUsageArchive.LoadAsync(path, CancellationToken.None));
            Assert.That(error?.InnerException?.Message, Does.Contain("Archive array exceeds"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static MonitorSample Sample(DateTimeOffset end, string name) =>
        new(end, 50, [new ProcessUsage(1, 1, name, 50, IoBytesPerSecond: 100) { GpuPercent = 25 }], 0)
        { IntervalSeconds = 60, IntervalCpuTicks = TimeSpan.TicksPerSecond * 60 };
}
