using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[SetCulture("en-US")]
[SetUICulture("en-US")]
internal sealed class AiMetricSelectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);

    private static readonly ProcessUsage[] Processes =
    [
        new(10, 1, "low", 5, 1024, 1024) { GpuPercent = 1 },
        new(11, 1, "high", 1, 4096, 8192) { GpuPercent = 40 },
        new(12, 1, "unknown", 0)
    ];

    [TestCase(AiSkillMetric.Memory, "4.1 KB")]
    [TestCase(AiSkillMetric.Io, "8.2 KB/s")]
    [TestCase(AiSkillMetric.Gpu, "40.0%")]
    public void LiveRankingUsesTheRequestedMetric(AiSkillMetric metric, string value)
    {
        var leads = new List<AiLead>();
        var text = AiSkillData.LivePerformance(new(Now.AddSeconds(-1), 10, Processes, 0), Now, false, metric, leads.Add)!;

        var label = metric switch
        {
            AiSkillMetric.Memory => Strings.ResidentMemory,
            AiSkillMetric.Io => Strings.ReadWriteIO,
            _ => Strings.GPU
        };
        Assert.That(text, Does.Contain(Strings.Format(Strings.RankedByMetric, label)).And.Contain($"high · {label}: {value}"));
        Assert.That(text.IndexOf("high ·", StringComparison.Ordinal), Is.LessThan(text.IndexOf("low ·", StringComparison.Ordinal)));
        Assert.That(leads.Single(), Is.EqualTo(new AiLead(null, null, "high")));
    }

    [TestCase(AiSkillMetric.Io, AiChartMetric.AppIo)]
    [TestCase(AiSkillMetric.Gpu, AiChartMetric.AppGpuTime)]
    public void AppUsageRanksAndChartsTheRequestedMetric(AiSkillMetric metric, AiChartMetric chartMetric)
    {
        var ledger = new UsageLedger(Now.AddMinutes(-1));
        ledger.Add(new(Now, 80, Processes, 0) { IntervalSeconds = 2, IntervalCpuTicks = TimeSpan.TicksPerSecond });
        var charts = new List<AiReplyChart>();
        var text = AiSkillData.AppUsage(ledger, Now, null, Now, metric, AiUsagePeriod.Session, addChart: charts.Add)!;

        var label = metric == AiSkillMetric.Io ? Strings.IO : Strings.UsageGpuTime;
        Assert.That(text, Does.Contain(Strings.Format(Strings.RankedByMetric, label)).And.Not.Contain("unknown"));
        Assert.That(text.IndexOf("high ·", StringComparison.Ordinal), Is.LessThan(text.IndexOf("low ·", StringComparison.Ordinal)));
        Assert.That(charts.Single().Metric, Is.EqualTo(chartMetric));
        Assert.That(charts[0].Points.Select(point => point.Label), Is.EqualTo(new[] { "high", "low" }));
        Assert.That(charts[0].Points[0].Value, Is.GreaterThan(charts[0].Points[1].Value));
    }

    [TestCase("GPU usage over the last 24 hours", "GPU utilization yesterday")]
    [TestCase("RAM usage over the last 24 hours", "RAM usage yesterday")]
    [TestCase("memory commit over the last 24 hours", "memory commit yesterday")]
    [TestCase("paging reads over the last 24 hours", "paging reads yesterday")]
    [TestCase("primary disk activity over the last 24 hours", "primary disk activity yesterday")]
    [TestCase("When did second disk activity peak in the last 2 hours?", "second disk activity yesterday")]
    [TestCase("CPU usage over the last 24 hours", "CPU usage yesterday")]
    [TestCase("Show top apps by disk I/O today", "Show top apps by disk I/O over yesterday")]
    [TestCase("Show top apps by GPU time today", "Show top apps by GPU time over yesterday")]
    [TestCase("Write a short poem", null)]
    public void RangeReplyKeepsTheEarlierMetric(string question, string? expected) =>
        Assert.That(AiDataIntent.HistoryRangeFollowUp("yesterday",
            [new("user", question), new("assistant", "Reading")]), Is.EqualTo(expected));

    [Test]
    public void RangeReplyNeedsAnAnsweredQuestion() =>
        Assert.That(AiDataIntent.HistoryRangeFollowUp("yesterday",
            [new("user", "CPU usage today"), new("user", "Again")]), Is.Null);

    [TestCase(AiDataSources.ProcessDetails, """{"scope":"process_details","pid":42}""")]
    [TestCase(AiDataSources.ProcessDetails, """{"scope":"process_details","application":"Codex"}""")]
    [TestCase(AiDataSources.PortOwner, """{"scope":"port_owner","port":8009}""")]
    [TestCase(AiDataSources.SamplePerformance, """{"scope":"sample_performance","duration_seconds":30,"pid":42}""")]
    [TestCase(AiDataSources.SamplePerformance, """{"scope":"sample_performance","duration_seconds":30}""")]
    [TestCase(AiDataSources.SamplePerformance, """{"scope":"sample_performance","duration_seconds":30,"application":"Codex"}""")]
    [TestCase(AiDataSources.AppCrashes, """{"scope":"app_crashes","application":"Codex"}""")]
    [TestCase(AiDataSources.NetworkTraffic, """{"scope":"network_traffic","metric":"network_total","application":"Codex"}""")]
    [TestCase(AiDataSources.NetworkTraffic, """{"scope":"network_traffic","metric":"network_rate"}""")]
    [TestCase(AiDataSources.History, """{"scope":"history","history_interval":true,"metric":"memory"}""")]
    [TestCase(AiDataSources.History, """{"scope":"history","window_minutes":90,"metric":"gpu"}""")]
    [TestCase(AiDataSources.History, """{"scope":"history","local_time":"14:15","metric":"memory"}""")]
    [TestCase(AiDataSources.History, """{"scope":"history","local_time":"14:15"}""")]
    [TestCase(AiDataSources.AppUsage, """{"scope":"app_usage","metric":"io","usage_date":"2026-12-20","application":"Codex"}""")]
    [TestCase(AiDataSources.AppUsage, """{"scope":"app_usage","metric":"io","usage_date":"2026-12-20"}""")]
    [TestCase(AiDataSources.AppUsage, """{"scope":"app_usage","metric":"gpu","usage_period":"today","application":"Codex"}""")]
    [TestCase(AiDataSources.AppUsage, """{"scope":"app_usage","metric":"cpu","usage_period":"yesterday"}""")]
    public void ReplayedArgumentsReadBackAsTheSameRequest(AiDataSources source, string json)
    {
        var request = Parse(source, json);
        Assert.That(Parse(source, AiDataTool.Arguments(request)), Is.EqualTo(request));
        Assert.That(JsonElement.DeepEquals(JsonElement.Parse(AiDataTool.Arguments(request)), JsonElement.Parse(json)),
            Is.True, AiDataTool.Arguments(request));
    }

    [TestCase("How high did RAM use climb in the last 2 hours?", """{"scope":"history","metric":"memory","usage_period":"last_12_hours"}""",
        """{"scope":"history","history_interval":true,"metric":"memory"}""")]
    [TestCase("When was the CPU busiest in the last 2 hours?", """{"scope":"history","window_minutes":120,"usage_period":"last_2_hours"}""",
        """{"scope":"history","window_minutes":120,"metric":"cpu"}""")]
    [TestCase("Which programs quit on me today?", """{"scope":"app_crashes","usage_period":"today"}""", """{"scope":"app_crashes"}""")]
    [TestCase("Which programs keep quitting?", """{"scope":"app_crashes","usage_period":"today"}""", null)]
    [TestCase("How high did RAM use climb last month?", """{"scope":"history","metric":"memory","usage_period":"last_30_days"}""", null)]
    [TestCase("How full was memory today?", """{"scope":"memory_pressure","usage_period":"today"}""", null)]
    [TestCase("Which programs quit on me today?", """{"scope":"app_crashes","usage_period":"today","usage_period":"today"}""", null)]
    [TestCase(null, """{"scope":"app_crashes","usage_period":"today"}""", null)]
    public void LocalReadsDropAUsagePeriodOnlyWhenTheQuestionGivesOne(string? question, string json, string? expected)
    {
        var call = new AiDataTool((AiDataSources)~0, localQuestion: question).Read([new("call", "read_winmon_data", json)]).Single();
        Assert.That(call.Rejection, expected is null ? Is.Not.Null : Is.Null);
        if (expected is not null)
            Assert.That(JsonElement.DeepEquals(JsonElement.Parse(AiDataTool.Arguments(call.Request)), JsonElement.Parse(expected)),
                Is.True, AiDataTool.Arguments(call.Request));
    }

    [TestCase("""{"scope":"history","metric":"cpu"}""")]
    [TestCase("""{"scope":"detailed_history","window_minutes":60}""")]
    [TestCase("""{"scope":"process_history"}""")]
    [TestCase("""{"scope":"app_crashes","usage_period":"today"}""")]
    [TestCase("""{"scope":"system_events","window_minutes":60}""")]
    [TestCase("""{"scope":"slowdown","history_interval":true}""")]
    [TestCase("""{"scope":"network_reliability","local_time":"14:15"}""")]
    [TestCase("""{"scope":"network_traffic","usage_period":"today"}""")]
    public void RefusalsNameStartAndEndOnlyToModelsOfferedThem(string json)
    {
        AiToolCall[] call = [new("call", "read_winmon_data", json)];
        Assert.That(new AiDataTool((AiDataSources)~0).Read(call).Single().Rejection, Does.Contain("start and end"));
        Assert.That(new AiDataTool((AiDataSources)~0, explicitRanges: false).Read(call).Single().Rejection,
            Does.StartWith("Not read.").And.Not.Contain("start and end"));
    }

    private static AiSkillRequest Parse(AiDataSources source, string json)
    {
        var call = new AiDataTool(source).Read([new("call", "read_winmon_data", json)]).Single();
        Assert.That(call.Rejection, Is.Null);
        return call.Request;
    }

    [TestCase(AiSkillMetric.Memory, null)]
    [TestCase(AiSkillMetric.Gpu, AiChartMetric.GpuUtilization)]
    [TestCase(AiSkillMetric.Io, AiChartMetric.PrimaryDiskActivity)]
    [TestCase(AiSkillMetric.SecondaryIo, AiChartMetric.SecondaryDiskActivity)]
    [TestCase(AiSkillMetric.Paging, AiChartMetric.PagingReads)]
    [TestCase(AiSkillMetric.Commit, AiChartMetric.CommitUtilization)]
    [TestCase(AiSkillMetric.PrimaryDiskTemperature, null)]
    [TestCase(AiSkillMetric.SecondaryDiskTemperature, null)]
    [TestCase(AiSkillMetric.CpuPerformanceLimited, null)]
    [TestCase(AiSkillMetric.GpuThermalLimited, null)]
    [TestCase(AiSkillMetric.NetworkReceive, null)]
    [TestCase(AiSkillMetric.NetworkSend, null)]
    [TestCase(AiSkillMetric.DiskRead, null)]
    [TestCase(AiSkillMetric.DiskWrite, null)]
    [TestCase(AiSkillMetric.SecondaryDiskRead, null)]
    [TestCase(AiSkillMetric.SecondaryDiskWrite, null)]
    [TestCase(AiSkillMetric.Cpu, AiChartMetric.CpuHistory)]
    public async Task HistoryReportsTheRequestedMetricsPeak(AiSkillMetric metric, AiChartMetric? chartMetric)
    {
        // Every measurement has its own value, so reading the wrong one changes the text.
        var sample = new MonitorSample(Now.AddMinutes(-3), 11, [], 0)
        {
            IntervalSeconds = 1,
            Resources = new ResourceSample
            {
                TotalMemoryBytes = 1000, UsedMemoryBytes = 220, CommitLimitBytes = 1000, CommittedBytes = 330,
                PagingReadsPerSecond = 44, GpuId = "gpu", GpuName = "GPU", GpuPercent = 55,
                DiskName = "C:", DiskActivePercent = 66, DiskReadBytesPerSecond = 7 * 1000, DiskWriteBytesPerSecond = 8 * 1000,
                SecondaryDiskName = "D:", SecondaryDiskActivePercent = 77,
                SecondaryDiskReadBytesPerSecond = 9 * 1000, SecondaryDiskWriteBytesPerSecond = 10 * 1000,
                NetworkId = "nic", NetworkName = "Ethernet", ReceiveBytesPerSecond = 12 * 1000, SendBytesPerSecond = 13 * 1000
            }
        };
        var charts = new List<AiReplyChart>();
        var (context, status) = await AiHistorySkill.CaptureAsync(null, Now, TimeZoneInfo.Utc, [sample], new(),
            lookbackMinutes: 10, peakMetric: metric, addChart: charts.Add);

        var expected = metric switch
        {
            AiSkillMetric.Memory => "22.0%",
            AiSkillMetric.Gpu => "55.0%",
            AiSkillMetric.Io => "66.0%",
            AiSkillMetric.SecondaryIo => "77.0%",
            AiSkillMetric.Paging => "44.0",
            AiSkillMetric.Commit => "33.0%",
            AiSkillMetric.NetworkReceive => "12.0 KB/s",
            AiSkillMetric.NetworkSend => "13.0 KB/s",
            AiSkillMetric.DiskRead => "7.0 KB/s",
            AiSkillMetric.DiskWrite => "8.0 KB/s",
            AiSkillMetric.SecondaryDiskRead => "9.0 KB/s",
            AiSkillMetric.SecondaryDiskWrite => "10.0 KB/s",
            AiSkillMetric.Cpu => "11.0%",
            _ => null // The sample has no thermal readings.
        };
        if (expected is null)
        {
            Assert.That((context, status), Is.EqualTo(((string?)null, status)));
            Assert.That(status, Does.Contain(Strings.AiHistoryNoReadings));
        }
        else
        {
            Assert.That(context, Does.Contain(expected));
        }
        Assert.That(charts.Select(chart => (AiChartMetric?)chart.Metric),
            Is.EqualTo(chartMetric is null ? [] : new AiChartMetric?[] { chartMetric }));
    }

    [TestCase("Compare the last three saved CPU incidents")]
    [TestCase("Find saved CPU incidents 2026-13-40")]
    [TestCase("Find saved CPU incidents 2027-01-01")]
    [TestCase("Inspect incident #F021BB58 page 0")]
    [TestCase("Compare incidents #F021BB58 and #F021BB58")]
    public void UnusableIncidentQuestionsAreNotResolved(string question) =>
        Assert.That(AiSavedIncidents.Resolve(question, Now, TimeZoneInfo.Utc), Is.Null);

    [TestCase("one", 1)]
    [TestCase("3", 3)]
    [TestCase("four", 4)]
    [TestCase("five", 5)]
    public void IncidentCountsComeFromTheQuestion(string count, int limit) =>
        Assert.That(AiSavedIncidents.Resolve($"Find the last {count} saved CPU incidents", Now, TimeZoneInfo.Utc)
            ?.SavedIncidents?.Limit, Is.EqualTo(limit));
}
