using System.IO;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiHistorySkillTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("History fixture", TimeSpan.FromHours(-6),
        "History fixture", "History fixture");
    private static readonly DateTimeOffset Target = new(2026, 12, 17, 14, 15, 0, TimeSpan.FromHours(-6));
    private static readonly DateTimeOffset Now = Target.AddHours(5).ToUniversalTime();

    [TestCase("What happened around 2:15 p.m. local time today?", "14:15")]
    [TestCase("What happened at 12:00 a.m. yesterday?", "yesterday 00:00")]
    [TestCase("Show history for 2026-12-17T14:15", "2026-12-17T14:15")]
    public void ExplicitQuestionsResolveToLocalHistory(string question, string expected) =>
        Assert.That(AiDataIntent.Identify(question), Is.EqualTo(new AiSkillRequest(AiDataSources.History, HistoryTime: expected)));

    [TestCase("What happened last Friday at 2:15 p.m.?", TestName = "HistoryRange_WeekdayNeedsAnExactDate")]
    [TestCase("What happened at 2:15 p.m.?", TestName = "HistoryRange_BareClockNeedsADate")]
    public void HistoryRange_AsksForClarification(string question)
    {
        var request = AiDataIntent.Identify(question);
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.History));
        Assert.That(AiQuestionRange.Resolve(request, question, Now, Zone), Is.Null);
    }

    [Test]
    public void HistoryRange_UsesExplicitIsoDate()
    {
        const string question = "What happened at 2:15 p.m. on 2026-12-11?";
        Assert.That(AiQuestionRange.Resolve(AiDataIntent.Identify(question), question, Now, Zone)?.HistoryTime,
            Is.EqualTo("2026-12-11T14:15"));
    }

    [Test]
    public async Task SummarizesTheRequestedLocalWindowWithoutGapsOrIdentifiersInTheMeasurements()
    {
        var observed = new ProcessUsage(147852, 15, "WindowApp", 91) { ImagePath = @"C:\private\WindowApp.exe" };
        MonitorSample[] samples =
        [
            Sample(Target.AddMinutes(-3), 99, new ProcessUsage(2, 10, "OutsideWindow", 99)),
            Sample(Target.AddMinutes(-1), 15),
            Sample(Target, 88, observed),
            Sample(Target.AddSeconds(1), 100) with { IsGap = true },
            Sample(Target.AddSeconds(4), 17)
        ];
        var (context, _) = await AiHistorySkill.CaptureAsync("14:15", Now, Zone, samples, new(),
            readBackgroundTrends: _ => throw new InvalidOperationException("Desktop samples already cover the request."));
        Assert.That(context, Does.Contain("14:13:00 -06:00").And.Contain("14:17:00 -06:00")
            .And.Contain("WindowApp").And.Contain(Strings.Format(Strings.PercentOneDecimal, 88))
            .And.Not.Contain("OutsideWindow").And.Not.Contain(@"C:\private").And.Not.Contain("147852"));
        Assert.That(context, Does.Contain(Strings.Format(Strings.AiHistoryCoverage,
            "2026-12-17 14:14:00 -06:00", "2026-12-17 14:15:04 -06:00", 3, 1)));
    }

    [TestCase("2026-03-08T02:30")]
    [TestCase("2026-11-01T01:30")]
    public async Task SkippedAndRepeatedLocalTimesAreNotGuessed(string time)
    {
        var eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        Assert.That((await AiHistorySkill.CaptureAsync(time, Now, eastern, [], new())).Status,
            Is.EqualTo(Strings.AiHistoryTimeInvalid));
    }

    [Test]
    public async Task UsesRetainedMinuteTrendsWhenSamplesHaveExpiredAndReportsMissingWindows()
    {
        var trends = new ResourceTrendArchive();
        trends.Add(Sample(Target.AddSeconds(15), 71));
        trends.Add(Sample(Target.AddSeconds(16), 72));
        var retained = await AiHistorySkill.CaptureAsync("14:15", Now, Zone, [], trends,
            readBackgroundTrends: _ => throw new InvalidOperationException("Desktop trends already cover the request."));
        Assert.That(retained.Context, Does.Contain(Strings.Format(Strings.AiHistoryTrendCoverage,
                "2026-12-17 14:15:00 -06:00", "2026-12-17 14:16:00 -06:00", 1))
            .And.Contain(Strings.Format(Strings.PercentOneDecimal, 72)));
        Assert.That((await AiHistorySkill.CaptureAsync("08:30", Now, Zone, [], trends)).Status,
            Is.EqualTo(Strings.AiHistoryNoReadings));
        Assert.That((await AiHistorySkill.CaptureAsync("22:15", Now, Zone, [], trends)).Status,
            Is.EqualTo(Strings.AiHistoryNoReadings));
    }

    [Test]
    public async Task LastDayUsesOnlyCompletedMinutesInsideTheWindow()
    {
        var history = new ResourceTrendArchive();
        var end = RollingUsageArchive.CompletedMinuteEnd(Now);
        history.Add(Sample(end.AddHours(-24), 99));
        history.Add(Sample(end.AddHours(-24).AddSeconds(1), 67));
        history.Add(Sample(end.AddSeconds(1), 98));

        var result = await AiHistorySkill.CaptureLastDayAsync(end.AddSeconds(15), Zone, [], history, CancellationToken.None);
        Assert.That(result.Context, Does.Contain(Strings.Format(Strings.AiHistoryMetric,
                Strings.Format(Strings.PercentOneDecimal, 67), Strings.Format(Strings.PercentOneDecimal, 67)))
            .And.Not.Contain(Strings.Format(Strings.PercentOneDecimal, 99))
            .And.Not.Contain(Strings.Format(Strings.PercentOneDecimal, 98)));
    }

    [Test]
    public async Task UsesTheBackgroundMinuteWhenDesktopSamplesOnlyCoverAnEdge()
    {
        var machine = new ResourceTrendArchive();
        machine.Add(Sample(Target.AddSeconds(10), 86));
        machine.Add(Sample(Target.AddSeconds(11), 90));
        var result = await AiHistorySkill.CaptureAsync("14:15", Now, Zone, [Sample(Target.AddMinutes(1), 10)], new(),
            readBackgroundTrends: _ => Task.FromResult(machine));
        Assert.That(result.Context, Does.Contain(Strings.BackgroundCollectionTitle)
            .And.Contain(Strings.Format(Strings.PercentOneDecimal, 90))
            .And.Not.Contain(Strings.Format(Strings.PercentOneDecimal, 10)));
    }

    [Test]
    public async Task PrefersRecentBackgroundSamplesAndNeverShowsTheirProcessNames()
    {
        var sample = Sample(Target, 75, new ProcessUsage(1, 1, "MachineApp", 61));
        var result = await AiHistorySkill.CaptureAsync("14:15", Target.AddMinutes(15), Zone, [], new(),
            readBackgroundSamples: _ => Task.FromResult<IReadOnlyList<MonitorSample>>([sample]),
            readBackgroundTrends: _ => throw new InvalidOperationException("Background samples already cover the request."));
        Assert.That(result.Context, Does.Contain(Strings.BackgroundCollectionTitle)
            .And.Contain(Strings.Format(Strings.PercentOneDecimal, 75)).And.Not.Contain("MachineApp"));
    }

    [Test]
    public async Task KeepsPartialDesktopDataWhenTheBackgroundArchiveCannotBeRead()
    {
        Func<CancellationToken, Task<ResourceTrendArchive>> unreadable =
            _ => Task.FromException<ResourceTrendArchive>(new IOException());
        var partial = await AiHistorySkill.CaptureAsync("14:15", Now, Zone, [Sample(Target.AddMinutes(1), 51)],
            new(), readBackgroundTrends: unreadable);
        var missing = await AiHistorySkill.CaptureAsync("14:15", Now, Zone, [], new(), readBackgroundTrends: unreadable);
        Assert.That(partial.Context, Does.Contain(Strings.Format(Strings.PercentOneDecimal, 51))
            .And.Not.Contain(Strings.BackgroundCollectionTitle));
        Assert.That(missing.Status, Is.EqualTo(Strings.AiHistoryBackgroundReadFailed));
    }

    [TestCase("14:15", true)]
    [TestCase("yesterday 00:00", true)]
    [TestCase("25:15", false)]
    public void ToolCallsValidateTheHistoryTime(string time, bool valid)
    {
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new
            {
                type = "tool_use", id = "history_1", name = "read_winmon_data", input = new { scope = "history", local_time = time }
            }
        }));
        var tool = new AiDataTool(AiDataSources.History);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        if (valid)
            Assert.That(tool.Complete().Single().Request, Is.EqualTo(new AiSkillRequest(AiDataSources.History, HistoryTime: time)));
        else
            Assert.Throws<AiException>(() => tool.Complete());
    }

    private static MonitorSample Sample(DateTimeOffset time, double cpu, params ProcessUsage[] processes) =>
        new(time, cpu, processes, 0) { IntervalSeconds = 1 };
}
