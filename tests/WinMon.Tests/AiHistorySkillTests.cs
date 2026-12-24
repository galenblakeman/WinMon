using System.IO;
using System.Net.Http;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiHistorySkillTests
{
    internal const string CombinedPeakQuestion = "What were the peak CPU usage and disk latency in last 12 hours. Use today";
    internal const string GpuTemperatureTrendQuestion = "How did GPU temperature change over the last 24 hours?";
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

    [TestCase("last 10 minutes", 10, (int)AiSkillMetric.Cpu)]
    [TestCase("Look back over last 10 minutes. Today.", 10, (int)AiSkillMetric.Cpu)]
    [TestCase("What was driving my CPU peaks in the last ten minutes?", 10, (int)AiSkillMetric.Cpu)]
    [TestCase("What drove CPU peaks over the last hour?", 60, (int)AiSkillMetric.Cpu)]
    [TestCase("Show CPU peaks over the last day", 1440, (int)AiSkillMetric.Cpu)]
    [TestCase("Show the memory peaks over the last 24 hours", 1440, (int)AiSkillMetric.Memory)]
    [TestCase("Show peak RAM usage over the last day", 1440, (int)AiSkillMetric.Memory)]
    [TestCase("Show GPU peaks over the last day", 1440, (int)AiSkillMetric.Gpu)]
    [TestCase(GpuTemperatureTrendQuestion, 1440, (int)AiSkillMetric.GpuTemperature)]
    [TestCase("GPU temp over the last day", 1440, (int)AiSkillMetric.GpuTemperature)]
    public void HistoryRange_UsesRollingMinutesWithoutRequiringAClockTime(string question, int minutes, int metric)
    {
        var request = AiDataIntent.IdentifyRequests(question).Single();
        Assert.That(request, Is.EqualTo(new AiSkillRequest(AiDataSources.History, (AiSkillMetric)metric, HistoryMinutes: minutes)));
        Assert.That(AiQuestionRange.Resolve(request, question, Now, Zone)?.HistoryMinutes, Is.EqualTo(minutes));
        Assert.That(AiQuestionRange.Resolve(request, "Look back over last 10 minutes yesterday.", Now, Zone), Is.Null);
    }

    [Test]
    public async Task GpuTemperatureHistoryWeightsRecordedTimeAndReportsPeaksAndGaps()
    {
        var end = Target.AddSeconds(20).ToUniversalTime();
        var start = end.AddHours(-24);
        var old = TemperatureSample(start.AddHours(1), 45, 4);
        var peak = TemperatureSample(old.Timestamp.AddMinutes(2), 85, 1);
        var recent = TemperatureSample(end.AddSeconds(-4), 70, 2);
        var gap = TemperatureSample(end.AddMinutes(-3), 99, 1) with { IsGap = true };
        var archive = new ResourceTrendArchive();
        archive.Add(TemperatureSample(start.AddSeconds(-1), 98, 1));
        archive.Add(peak);
        archive.Add(recent);
        var background = new ResourceTrendArchive();
        background.Add(old);
        background.Add(peak);

        var (context, _) = await AiHistorySkill.CaptureAsync(null, end, Zone, [peak, gap, recent], archive,
            readBackgroundTrends: _ => Task.FromResult(background),
            lookbackMinutes: 1440, peakMetric: AiSkillMetric.GpuTemperature);

        Assert.That(context, Does.Contain(Strings.Format(Strings.AiHistoryWindow,
                "2026-12-16 14:15:20 -06:00", "2026-12-17 14:15:20 -06:00"))
            .And.Contain($"Fixture GPU · {Strings.Format(Strings.AiHistoryMetric, "57.9 °C", "85.0 °C")}")
            .And.Contain(Strings.Format(Strings.AiHistoryMetric, "53.0 °C", "85.0 °C"))
            .And.Contain(Strings.Format(Strings.AiHistoryMetric, "70.0 °C", "70.0 °C"))
            .And.Contain("85.0 °C · 2026-12-16 15:17:20 -06:00")
            .And.Contain(Strings.Format(Strings.AiHistoryDurationCoverage, "0:00:07", "23:59:53"))
            .And.Contain("2026-12-16 15:18:00 -06:00 – 2026-12-17 14:15:00 -06:00")
            .And.Not.Contain("98.0 °C").And.Not.Contain("99.0 °C"));
    }

    internal static MonitorSample TemperatureSample(DateTimeOffset at, double celsius, double seconds) =>
        new(at, null, [], 0)
        {
            IntervalSeconds = seconds,
            Resources = new ResourceSample
            {
                GpuId = "fixture-gpu", GpuName = "Fixture GPU",
                GpuThermals = [new("fixture-gpu", "Fixture GPU", celsius, null, null, null, null)]
            }
        };

    [TestCase(CombinedPeakQuestion, 720, 720)]
    [TestCase("Show CPU peaks and disk response time in the last hour", 60, 60)]
    [TestCase("Show CPU peaks in the last hour and disk latency in the last 12 hours", 60, 720)]
    public void CombinedHistoryPeakQuestionsResolveTheRangeForEachMetric(string question, int cpuMinutes, int diskMinutes)
    {
        var requests = AiDataIntent.IdentifyRequests(question);
        Assert.That(requests, Is.EqualTo(new[]
        {
            new AiSkillRequest(AiDataSources.History, AiSkillMetric.Cpu, HistoryMinutes: cpuMinutes),
            new AiSkillRequest(AiDataSources.History, AiSkillMetric.DiskLatency, HistoryMinutes: diskMinutes)
        }));
        Assert.That(requests.Select(request => AiQuestionRange.Resolve(request, question, Now, Zone)?.HistoryMinutes),
            Is.EqualTo(new[] { cpuMinutes, diskMinutes }));
    }

    [TestCase("How long does it typically take my CPU temperature to return to baseline after a utilization spike?",
        new[] { (int)AiSkillMetric.CpuTemperature, (int)AiSkillMetric.Cpu })]
    [TestCase("How long does my GPU temperature take to drop after a load spike?", new[] { (int)AiSkillMetric.GpuTemperature, (int)AiSkillMetric.Gpu })]
    [TestCase("Show CPU temperature peaks in the last hour", new[] { (int)AiSkillMetric.CpuTemperature })]
    public void TemperatureQuestionsAboutLoadAlsoReadUtilization(string question, int[] metrics) =>
        Assert.That(AiDataIntent.IdentifyRequests(question).Select(request => (int)request.Metric), Is.EqualTo(metrics));

    [Test]
    public void CombinedHistoryPeakQuestionsSupportMoreThanTwoMetrics()
    {
        const string question = "Show GPU peaks, CPU temperature and disk response time in the last hour";
        var requests = AiDataIntent.IdentifyRequests(question);
        Assert.That(requests.Select(request => request.Metric),
            Is.EqualTo(new[] { AiSkillMetric.Gpu, AiSkillMetric.CpuTemperature, AiSkillMetric.DiskLatency }));
        Assert.That(requests.Select(request => AiQuestionRange.Resolve(request, question, Now, Zone)?.HistoryMinutes),
            Is.EqualTo(new[] { 60, 60, 60 }));
    }

    [Test]
    public async Task RollingHistoryAttributesEachMinutePeakToItsOwnProcessSample()
    {
        var end = Target.AddSeconds(20);
        var start = end.AddMinutes(-10);
        MonitorSample[] samples =
        [
            Sample(start.AddSeconds(-1), 100, new ProcessUsage(10, 1, "BeforeWindow", 99)),
            Sample(start, 86, new ProcessUsage(11, 1, "BoundaryApp", 62) { ImagePath = @"C:\private\Boundary.exe" }),
            Sample(end.AddMinutes(-5), 97, new ProcessUsage(12, 1, "HighestPeakApp", 71)),
            Sample(end.AddMinutes(-5).AddSeconds(1), 96, new ProcessUsage(13, 1, "SameMinuteApp", 70)),
            Sample(end.AddMinutes(-4), 99, new ProcessUsage(14, 1, "GapApp", 89)) with { IsGap = true },
            Sample(end, 93, new ProcessUsage(15, 1, "ResourceOnlyApp", 52)) with { ResourceOnly = true },
            Sample(end.AddSeconds(1), 98, new ProcessUsage(16, 1, "FutureApp", 80))
        ];
        var (context, _) = await AiHistorySkill.CaptureAsync(null, end, Zone, samples, new(), lookbackMinutes: 10);
        Assert.That(context, Does.Contain(Strings.Format(Strings.AiHistoryWindow,
                "2026-12-17 14:05:20 -06:00", "2026-12-17 14:15:20 -06:00"))
            .And.Contain($"HighestPeakApp · {Strings.Format(Strings.PercentOneDecimal, 71)}")
            .And.Contain($"BoundaryApp · {Strings.Format(Strings.PercentOneDecimal, 62)}")
            .And.Contain($"{Strings.Format(Strings.AiHistoryCpuApps, "2026-12-17 14:15:20 -06:00")} · {Strings.Unavailable}")
            .And.Not.Contain("BeforeWindow").And.Not.Contain("SameMinuteApp").And.Not.Contain("GapApp")
            .And.Not.Contain("ResourceOnlyApp").And.Not.Contain("FutureApp").And.Not.Contain(@"C:\private"));
    }

    [TestCase(10, true)]
    [TestCase(0, false)]
    [TestCase(1440, true)]
    [TestCase(10080, true)]
    [TestCase(10081, false)]
    public void ToolCallsValidateRollingHistoryMinutes(int minutes, bool valid)
    {
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new
            {
                type = "tool_use", id = "history_window", name = "read_winmon_data",
                input = new { scope = "history", window_minutes = minutes }
            }
        }));
        var tool = new AiDataTool(AiDataSources.History);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        if (valid)
            Assert.That(tool.Complete().Single().Request, Is.EqualTo(new AiSkillRequest(AiDataSources.History, HistoryMinutes: minutes)));
        else
            Assert.That(tool.Complete().Single().Rejection, Is.Not.Null);
    }

    [Test]
    public async Task RollingDayUsesArchivedPeaksAndAttributesOnlyMatchingDetailedReadings()
    {
        var archived = Sample(Target.AddHours(-20), 99);
        var detailed = Sample(Target.AddMinutes(-25), 92, new ProcessUsage(1, 1, "RetainedApp", 61));
        var trends = new ResourceTrendArchive();
        trends.Add(archived);
        trends.Add(detailed);
        var (context, _) = await AiHistorySkill.CaptureAsync(null, Target, Zone,
            [Sample(archived.Timestamp.AddSeconds(1), 20, new ProcessUsage(2, 1, "NearbyApp", 12)), detailed],
            trends, lookbackMinutes: 1440);
        Assert.That(context, Does.Contain($"{Strings.CPU} · {Strings.Format(Strings.GaugePeakValue, Strings.Format(Strings.PercentOneDecimal, 99))} (2026-12-16 18:15:00 -06:00)")
            .And.Contain($"{Strings.Format(Strings.AiHistoryCpuApps, "2026-12-16 18:15:00 -06:00")} · {Strings.Unavailable}")
            .And.Contain($"RetainedApp · {Strings.Format(Strings.PercentOneDecimal, 61)}")
            .And.Not.Contain("NearbyApp"));
    }

    [TestCase((int)AiSkillMetric.Memory, "MemoryLeader")]
    [TestCase((int)AiSkillMetric.Gpu, "GpuLeader")]
    [TestCase((int)AiSkillMetric.Io, "IoLeader")]
    public async Task RollingPeakRanksProcessesByTheSelectedResource(int metric, string leader)
    {
        var peak = Sample(Target.AddMinutes(-20), 9,
            new ProcessUsage(1, 1, "MemoryLeader", 1, WorkingSetBytes: 5UL << 30),
            new ProcessUsage(2, 1, "GpuLeader", 1) { GpuId = "gpu-1", GpuPercent = 60 },
            new ProcessUsage(3, 1, "OtherAdapter", 1) { GpuId = "gpu-2", GpuPercent = 99 },
            new ProcessUsage(4, 1, "IoLeader", 2, IoBytesPerSecond: 32L << 20),
            new ProcessUsage(5, 1, "CpuLeader", 5))
            with
            {
                Resources = new ResourceSample
                {
                    UsedMemoryBytes = 8UL << 30, TotalMemoryBytes = 10UL << 30,
                    GpuId = "gpu-1", GpuPercent = 82, DiskActivePercent = 90
                }
            };
        var (context, _) = await AiHistorySkill.CaptureAsync(null, Target, Zone, [peak], new(),
            lookbackMinutes: 60, peakMetric: (AiSkillMetric)metric);
        Assert.That(context, Does.Contain(leader).And.Not.Contain("CpuLeader").And.Not.Contain("OtherAdapter"));
    }

    [Test]
    public async Task RollingPeaksListFiveSeparateSpikesWithTheirSpans()
    {
        // One reading per minute: a 20% baseline, a three-minute spike at 80% with a 45% shoulder, and six one-minute spikes.
        var start = Target.AddMinutes(-60);
        var values = Enumerable.Repeat(20.0, 60).ToArray();
        values[10] = 60; values[11] = 80; values[12] = 60; values[13] = 45;
        foreach (var (minute, cpu) in new[] { (20, 70.0), (25, 66.0), (30, 64.0), (35, 62.0), (40, 61.0), (45, 30.0) })
            values[minute] = cpu;
        var samples = values.Select((cpu, minute) => Sample(start.AddMinutes(minute).AddSeconds(30), cpu)).ToArray();

        var (context, _) = await AiHistorySkill.CaptureAsync(null, Target, Zone, samples, new(), lookbackMinutes: 60);

        string Percent(double value) => Strings.Format(Strings.PercentOneDecimal, value);
        string Peak(double value) => Strings.Format(Strings.GaugePeakValue, Percent(value));
        Assert.That(context, Does.Contain(Strings.Format(Strings.AiHistorySpikeSpan, "2026-12-17 13:25:00 -06:00",
            "2026-12-17 13:28:00 -06:00", UsageText.Duration(TimeSpan.FromMinutes(3)), Percent(50))));
        Assert.That(context, Does.Contain($"{Strings.CPU} · {Peak(70)}").And.Contain($"{Strings.CPU} · {Peak(62)}")
            .And.Not.Contain($"{Strings.CPU} · {Peak(61)}").And.Not.Contain($"{Strings.CPU} · {Peak(45)}"));
        Assert.That(context!.Split('\n').Count(line => line.StartsWith($"{Strings.CPU} · {Peak(0)[..2]}")), Is.EqualTo(5));
    }

    [Test]
    public async Task RollingPeaksGiveOneTimeWeightedAverage()
    {
        // The same minute from both sources must count once.
        var low = Sample(Target.AddMinutes(-10), 10) with { IntervalSeconds = 3 };
        var high = Sample(Target.AddMinutes(-5), 70);
        var trends = new ResourceTrendArchive();
        trends.Add(low);
        trends.Add(high);
        var (context, _) = await AiHistorySkill.CaptureAsync(null, Target, Zone, [low, high], trends, lookbackMinutes: 60);

        string Percent(double value) => Strings.Format(Strings.PercentOneDecimal, value);
        Assert.That(context, Does.Contain($"{Strings.CPU} · {Strings.Format(Strings.AiHistoryMetric, Percent(25), Percent(70))}"));
    }

    [Test]
    public async Task AMinuteCoveringAGpuChangeLeavesTheAverageOut()
    {
        MonitorSample Gpu(int second, string id, double percent) => Sample(Target.AddMinutes(-10).AddSeconds(second), 5) with
        {
            Resources = new ResourceSample { GpuId = id, GpuName = id, GpuPercent = percent }
        };
        var (context, _) = await AiHistorySkill.CaptureAsync(null, Target, Zone,
            [Gpu(10, "first", 90), Gpu(20, "second", 10), Gpu(80, "second", 10)], new(), lookbackMinutes: 60, peakMetric: AiSkillMetric.Gpu);

        var average = Strings.Format(Strings.AiHistoryMetric, "|", "|").Split('|')[0];
        Assert.That(context, Does.Contain(Strings.Format(Strings.PercentOneDecimal, 90)).And.Not.Contain(average));
    }

    [Test]
    public async Task SecondDiskActivityHasItsOwnRollingPeaks()
    {
        var peak = Sample(Target.AddMinutes(-20), 9, new ProcessUsage(4, 1, "IoLeader", 2, IoBytesPerSecond: 32L << 20)) with
        {
            Resources = new ResourceSample
            {
                DiskName = "C:", DiskActivePercent = 12, SecondaryDiskName = "D:", SecondaryDiskActivePercent = 77
            }
        };
        var plots = new List<AiReplyChart>();
        var (context, _) = await AiHistorySkill.CaptureAsync(null, Target, Zone, [peak], new(),
            lookbackMinutes: 60, peakMetric: AiSkillMetric.SecondaryIo, addChart: plots.Add);
        Assert.That(plots.Single().Metric, Is.EqualTo(AiChartMetric.SecondaryDiskActivity));
        Assert.That(plots.Single().Points.Single().Value, Is.EqualTo(77));
        Assert.That(context, Does.Contain($"{Strings.FlightRecorderTrendSecondaryDisk} · D: · {Strings.Format(Strings.GaugePeakValue, Strings.Format(Strings.PercentOneDecimal, 77))}")
            .And.Contain("IoLeader").And.Not.Contain(Strings.Format(Strings.PercentOneDecimal, 12)));

        using var block = JsonDocument.Parse("""
            {"content_block":{"type":"tool_use","id":"disk_2","name":"read_winmon_data","input":{"scope":"history","window_minutes":60,"metric":"secondary_io"}}}
            """);
        var tool = new AiDataTool(AiDataSources.History);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        Assert.That(tool.Complete().Single().Request,
            Is.EqualTo(new AiSkillRequest(AiDataSources.History, AiSkillMetric.SecondaryIo, HistoryMinutes: 60)));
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
    public async Task LastDayCombinesComplementaryMinutesAndCountsAnOverlapOnce()
    {
        var end = RollingUsageArchive.CompletedMinuteEnd(Now);
        var desktop = new ResourceTrendArchive();
        desktop.Add(Sample(end.AddMinutes(-1).AddSeconds(1), 90));
        var background = new ResourceTrendArchive();
        background.Add(Sample(end.AddMinutes(-3).AddSeconds(1), 10));
        background.Add(Sample(end.AddMinutes(-2).AddSeconds(1), 20));
        background.Add(Sample(end.AddMinutes(-1).AddSeconds(1), 99));

        var result = await AiHistorySkill.CaptureLastDayAsync(end, Zone, [], desktop, CancellationToken.None,
            _ => Task.FromResult(background));

        Assert.That(result.Context, Does.Contain(Strings.BackgroundCollectionTitle)
            .And.Contain(Strings.Format(Strings.AiHistoryMetric,
                Strings.Format(Strings.PercentOneDecimal, 40), Strings.Format(Strings.PercentOneDecimal, 90)))
            .And.Contain(Strings.Format(Strings.ConnectionsTrafficCoverage, 3)));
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
    public async Task RollingPeaksFillMissingTimeFromBackgroundSamples()
    {
        var background = Sample(Target.AddMinutes(-5), 75, new ProcessUsage(1, 1, "MachineApp", 61));
        var (context, _) = await AiHistorySkill.CaptureAsync(null, Target, Zone, [Sample(Target.AddMinutes(-1), 20)], new(),
            readBackgroundSamples: _ => Task.FromResult<IReadOnlyList<MonitorSample>>([background]), lookbackMinutes: 10);
        Assert.That(context, Does.Contain(Strings.BackgroundCollectionTitle)
            .And.Contain(Strings.Format(Strings.PercentOneDecimal, 75)).And.Not.Contain("MachineApp"));
    }

    [Test]
    public async Task RollingPeaksReportAnUnreadableBackgroundHistoryOnlyWhenNothingElseWasRecorded()
    {
        Func<CancellationToken, Task<IReadOnlyList<MonitorSample>>> unreadable =
            _ => Task.FromException<IReadOnlyList<MonitorSample>>(new IOException());
        var missing = await AiHistorySkill.CaptureAsync(null, Target, Zone, [], new(),
            readBackgroundSamples: unreadable, lookbackMinutes: 10);
        var partial = await AiHistorySkill.CaptureAsync(null, Target, Zone, [Sample(Target.AddMinutes(-1), 51)], new(),
            readBackgroundSamples: unreadable, lookbackMinutes: 10);
        Assert.That(missing.Context, Is.Null);
        Assert.That(missing.Status, Does.Contain(Strings.AiHistoryBackgroundReadFailed));
        Assert.That(partial.Context, Does.Contain(Strings.Format(Strings.PercentOneDecimal, 51))
            .And.Not.Contain(Strings.BackgroundCollectionTitle));
        Assert.That(partial.Status, Is.Empty);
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

    [TestCase("""{"scope":"history","local_time":"yesterday 18:24","metric":"cpu_temperature"}""",
        (int)AiSkillMetric.CpuTemperature, "yesterday 18:24", false)]
    [TestCase("""{"scope":"history","local_time":"2026-12-19T18:24:30"}""", (int)AiSkillMetric.Cpu, "2026-12-19T18:24:30", false)]
    [TestCase("""{"scope":"history","start":"2026-12-20T18:00","end":"2026-12-20T18:10","window_minutes":10,"metric":"io"}""",
        (int)AiSkillMetric.Io, null, true)]
    public void ToolCallsAcceptCommonHistoryVariants(string json, int metric, string? time, bool range)
    {
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new { type = "tool_use", id = "history_2", name = "read_winmon_data",
                input = JsonSerializer.Deserialize<JsonElement>(json) }
        }));
        var tool = new AiDataTool(AiDataSources.History);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        var call = tool.Complete().Single();
        Assert.That(call.Rejection, Is.Null);
        Assert.That((call.Request.Metric, call.Request.HistoryTime, call.Request.Start is not null),
            Is.EqualTo(((AiSkillMetric)metric, time, range)));
    }

    [Test]
    public void RefusedHistoryCallsSayWhichArgumentsHistoryTakes()
    {
        using var block = JsonDocument.Parse("""
            {"content_block":{"type":"tool_use","id":"history_3","name":"read_winmon_data","input":{"scope":"history","local_time":"18:24","window_minutes":10}}}
            """);
        var tool = new AiDataTool(AiDataSources.History);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        Assert.That(tool.Complete().Single().Rejection, Does.Contain("exactly one period").And.Contain("window_minutes"));
    }

    [TestCase("""{"scope":"app_crashes","start":"2026-12-20T18:00"}""", (int)AiDataSources.AppCrashes, false)]
    [TestCase("""{"scope":"network_traffic","end":"2026-12-20T18:10"}""", (int)AiDataSources.NetworkTraffic, true)]
    public void RefusedTimedCallsSayHowToSendAPeriod(string input, int sources, bool network)
    {
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new { type = "tool_use", id = "timed_1", name = "read_winmon_data",
                input = JsonSerializer.Deserialize<JsonElement>(input) }
        }));
        var tool = new AiDataTool((AiDataSources)sources);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        var rejection = tool.Complete().Single().Rejection;
        Assert.That(rejection, Does.Contain("start and end together"));
        Assert.That(rejection!.Contains("network_total"), Is.EqualTo(network));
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
            Assert.That(tool.Complete().Single().Rejection, Is.Not.Null);
    }

    private static MonitorSample Sample(DateTimeOffset time, double cpu, params ProcessUsage[] processes) =>
        new(time, cpu, processes, 0) { IntervalSeconds = 1 };
}

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void AskAiGpuTemperatureTrendUsesRetainedHistory()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        var now = DateTimeOffset.UtcNow;
        window.ResourceTrendsForFixture.Add(AiHistorySkillTests.TemperatureSample(now.AddHours(-15), 44, 1));
        var recent = AiHistorySkillTests.TemperatureSample(now.AddMinutes(-2), 70, 1);
        window.Session.Record(recent, recent);
        using var handler = new UsageReplyHandler(answer: "The recorded GPU temperature rose from 44 to 70 °C.");
        using var http = new HttpClient(handler);
        TestDispatcher.Run(() => window.AskAi.AskAiAsync(AiHistorySkillTests.GpuTemperatureTrendQuestion,
            new AiClient(http, http), _ => null));

        using var sent = JsonDocument.Parse(handler.Payloads.Single());
        Assert.That(sent.RootElement.TryGetProperty("tools", out _), Is.False);
        var prompt = sent.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        Assert.That(prompt, Does.Contain(Strings.Format(Strings.AiHistoryMetric, "57.0 °C", "70.0 °C"))
            .And.Contain(Strings.Format(Strings.AiHistoryDurationCoverage, "0:00:02", "23:59:58")));
        Assert.That(panel.Lines[^1].WinMonData, Does.Contain("Fixture GPU"));
    }

    [Test]
    public void AskAiCombinedHistoryPeaksUseTheSameRollingWindowInTheReply()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        var now = DateTimeOffset.UtcNow;
        var cpuPeak = new MonitorSample(now.AddMinutes(-9), 94, [new(12, 1, "CpuPeakApp", 81)], 0)
            { Resources = new ResourceSample { DiskName = "C:", DiskResponseSeconds = 0.004 } };
        var diskPeak = new MonitorSample(now.AddMinutes(-5), 16, [new(13, 1, "DiskPeakApp", 2, IoBytesPerSecond: 1024)], 0)
            { Resources = new ResourceSample { DiskName = "C:", DiskResponseSeconds = 0.065 } };
        window.Session.Record(cpuPeak, cpuPeak);
        window.Session.Record(diskPeak, diskPeak);
        using var handler = new UsageReplyHandler(answer: "Here are the recorded CPU and disk latency peaks.");
        using var http = new HttpClient(handler);
        TestDispatcher.Run(() =>
            window.AskAi.AskAiAsync(AiHistorySkillTests.CombinedPeakQuestion, new AiClient(http, http), _ => null));

        using var sent = JsonDocument.Parse(handler.Payloads.Single());
        Assert.That(sent.RootElement.TryGetProperty("tools", out _), Is.False);
        var reply = panel.Lines[^1];
        Assert.That(reply.WinMonData, Does.Contain("CpuPeakApp").And.Contain("DiskPeakApp").And.Contain("65.0 ms"));
        var windowHeading = Strings.AiHistoryWindow.Split("{0}", StringSplitOptions.None)[0];
        var windowLines = reply.WinMonData!.Split('\n')
            .Where(line => line.StartsWith(windowHeading, StringComparison.Ordinal)).ToArray();
        Assert.That(windowLines, Has.Length.EqualTo(2));
        Assert.That(windowLines[0], Is.EqualTo(windowLines[1]));
    }

    [TestCase("Look back over last 10 minutes. Today.", "CPU", 7)]
    [TestCase("Last hour", "CPU", 42)]
    [TestCase("Last day", "GPU", 55)]
    public void AskAiRollingHistoryFollowUpKeepsTheResourceAndAttachesRecordedPeaks(string question, string resource, int olderMinutes)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Session.History.Resize(3600);
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        window.AskAi.ConversationForFixture = new AiMessage[]
        {
            new("user", $"What is driving my {resource} peaks?"),
            new("assistant", "I can check recent history.") { WinMonData = "Previous live snapshot" }
        };
        var now = DateTimeOffset.UtcNow;
        var first = new MonitorSample(now.AddMinutes(-olderMinutes), 96, [new ProcessUsage(12, 1, "FirstPeakApp", 60) { GpuPercent = 50 }], 0)
            { Resources = new ResourceSample { GpuPercent = 70 } };
        var second = new MonitorSample(now.AddMinutes(-2), 81, [new ProcessUsage(13, 1, "SecondPeakApp", 57) { GpuPercent = 56 }], 0)
            { Resources = new ResourceSample { GpuPercent = 73 } };
        window.Session.Record(first, first);
        window.Session.Record(second, second);
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        TestDispatcher.Run(() => window.AskAi.AskAiAsync(question, new AiClient(http, http), _ => null));

        using var sent = JsonDocument.Parse(handler.Payloads.Single());
        Assert.That(sent.RootElement.TryGetProperty("tools", out _), Is.False);
        var prompt = sent.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        Assert.That(prompt, Does.Contain($"{resource} ·").And.Contain("FirstPeakApp").And.Contain("SecondPeakApp"));
        var reply = panel.Lines[^1];
        Assert.That(reply.WinMonData, Does.Contain("FirstPeakApp").And.Contain("SecondPeakApp"));
    }
}
