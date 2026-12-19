using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

public sealed class RollingUsageArchiveTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    [Test]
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

    private static MonitorSample Sample(DateTimeOffset end, string name) =>
        new(end, 50, [new ProcessUsage(1, 1, name, 50, IoBytesPerSecond: 100) { GpuPercent = 25 }], 0)
        { IntervalSeconds = 60, IntervalCpuTicks = TimeSpan.TicksPerSecond * 60 };
}
