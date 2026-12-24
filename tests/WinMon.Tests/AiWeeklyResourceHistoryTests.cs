using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

[SetCulture("en-US")]
public sealed class AiWeeklyResourceHistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 18, 17, 0, TimeSpan.Zero);

    [TestCase("Show CPU peaks over the last seven days", (int)AiSkillMetric.Cpu, 168)]
    [TestCase("Show RAM usage over the last two days", (int)AiSkillMetric.Memory, 48)]
    [TestCase("Show primary disk activity over the last 168 hours", (int)AiSkillMetric.Io, 168)]
    [TestCase("Plot paging reads over the last seven days", (int)AiSkillMetric.Paging, 168)]
    [TestCase("Plot memory commit for the last three days", (int)AiSkillMetric.Commit, 72)]
    [TestCase("How did GPU utilization change over the last seven days?", (int)AiSkillMetric.Gpu, 168)]
    [TestCase("Chart GPU utilization over the last 169 hours", (int)AiSkillMetric.Gpu, 0)]
    public void ResolvesBoundedResourceHistory(string prompt, int metric, int hours)
    {
        var request = AiDataIntent.IdentifyRequests(prompt).Single();
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.History));
        Assert.That(request.Metric, Is.EqualTo((AiSkillMetric)metric));
        var range = AiQuestionRange.Resolve(request, prompt, Now, TimeZoneInfo.Utc);
        if (hours == 0)
        {
            Assert.That(range, Is.Null);
            return;
        }
        Assert.That(range, Is.Not.Null);
        Assert.That(range!.Value.HistoryStart ?? Now.AddMinutes(-range.Value.HistoryMinutes!.Value),
            Is.EqualTo(Now.AddHours(-hours)));
        Assert.That(range.Value.HistoryEnd ?? Now, Is.EqualTo(Now));
    }

    [Test]
    public async Task AdditionalThermalHistoryReadsOnlyObservedValues()
    {
        var readings = new ResourceSample
        {
            DiskName = "C:",
            DiskTemperatureCelsius = 61,
            CpuPerformanceLimitPercent = 85
        };
        var sample = new MonitorSample(Now.AddMinutes(-2), 10, [], 0)
            { Resources = readings, IntervalSeconds = 1 };
        var archive = new ResourceTrendArchive();
        archive.Add(sample);
        Assert.That(AiDataIntent.Identify("Show primary disk temperature over last 24 hours").Metric,
            Is.EqualTo(AiSkillMetric.PrimaryDiskTemperature));
        var (disk, _) = await AiHistorySkill.CaptureAsync(null, Now, TimeZoneInfo.Utc, [], archive,
            lookbackMinutes: 5, peakMetric: AiSkillMetric.PrimaryDiskTemperature);
        Assert.That(disk, Does.Contain("61.0 °C"));
        var (limit, _) = await AiHistorySkill.CaptureAsync(null, Now, TimeZoneInfo.Utc, [], archive,
            lookbackMinutes: 5, peakMetric: AiSkillMetric.CpuPerformanceLimited);
        Assert.That(limit, Does.Contain(Strings.PerformanceLimited).And.Contain(Strings.SettingsOn));
        var (missing, _) = await AiHistorySkill.CaptureAsync(null, Now, TimeZoneInfo.Utc, [], archive,
            lookbackMinutes: 5, peakMetric: AiSkillMetric.GpuThermalLimited);
        Assert.That(missing, Is.Null);
    }

    [Test]
    public async Task NetworkHistoryReportsEachDirectionFromArchiveAndRecentSamples()
    {
        var network = new ResourceSample { NetworkId = "eth", NetworkName = "Ethernet" };
        var archive = new ResourceTrendArchive();
        archive.Add(new MonitorSample(Now.AddMinutes(-30), 10, [], 0)
            { Resources = network with { ReceiveBytesPerSecond = 2_000_000, SendBytesPerSecond = 3_000 }, IntervalSeconds = 1 });
        MonitorSample[] recent =
        [
            new(Now.AddMinutes(-2), 10, [], 0)
                { Resources = network with { ReceiveBytesPerSecond = 500, SendBytesPerSecond = 4_000_000 }, IntervalSeconds = 1 }
        ];

        var (receive, _) = await AiHistorySkill.CaptureAsync(null, Now, TimeZoneInfo.Utc, recent, archive,
            lookbackMinutes: 60, peakMetric: AiSkillMetric.NetworkReceive);
        var (send, _) = await AiHistorySkill.CaptureAsync(null, Now, TimeZoneInfo.Utc, recent, archive,
            lookbackMinutes: 60, peakMetric: AiSkillMetric.NetworkSend);

        Assert.That(receive, Does.StartWith(Strings.History)
            .And.Contain($"{Strings.FlightRecorderTrendReceive} · Ethernet · {Strings.Format(Strings.GaugePeakValue, UsageText.Bytes(2_000_000) + "/s")}"));
        Assert.That(send, Does.Contain($"{Strings.FlightRecorderTrendSend} · Ethernet · {Strings.Format(Strings.GaugePeakValue, UsageText.Bytes(4_000_000) + "/s")}"));
    }

    [Test]
    public async Task DiskThroughputHistoryReportsReadsAndWritesSeparately()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(new MonitorSample(Now.AddMinutes(-30), 10, [], 0)
        {
            Resources = new ResourceSample { DiskName = "C:", DiskReadBytesPerSecond = 7_000_000, DiskWriteBytesPerSecond = 9_000 },
            IntervalSeconds = 1
        });

        var (read, _) = await AiHistorySkill.CaptureAsync(null, Now, TimeZoneInfo.Utc, [], archive,
            lookbackMinutes: 60, peakMetric: AiSkillMetric.DiskRead);
        var (write, _) = await AiHistorySkill.CaptureAsync(null, Now, TimeZoneInfo.Utc, [], archive,
            lookbackMinutes: 60, peakMetric: AiSkillMetric.DiskWrite);

        Assert.That(read, Does.Contain($"{Strings.DetailRead} · C: · {Strings.Format(Strings.GaugePeakValue, UsageText.Bytes(7_000_000) + "/s")}"));
        Assert.That(write, Does.Contain($"{Strings.DetailWrite} · C: · {Strings.Format(Strings.GaugePeakValue, UsageText.Bytes(9_000) + "/s")}"));
    }

    [Test]
    public void SevenDayModelWindowMustMatchTheUserQuestion()
    {
        var request = new AiSkillRequest(AiDataSources.History, AiSkillMetric.Paging, HistoryMinutes: 10_080);
        Assert.That(AiQuestionRange.Resolve(request, "Plot paging over the last seven days", Now, TimeZoneInfo.Utc),
            Is.EqualTo(new AiQuestionRange(HistoryStart: Now.AddDays(-7), HistoryEnd: Now)));
        Assert.That(AiQuestionRange.Resolve(request, "Plot paging over the last three days", Now, TimeZoneInfo.Utc), Is.Null);
    }

    [TestCase((int)AiSkillMetric.Paging, (int)AiChartMetric.PagingReads, 250)]
    [TestCase((int)AiSkillMetric.Commit, (int)AiChartMetric.CommitUtilization, 108)]
    [TestCase((int)AiSkillMetric.Gpu, (int)AiChartMetric.GpuUtilization, 79)]
    public async Task WeeklyChartsUseRetainedPeaksAndReportOnlyObservedCoverage(int metric, int chartMetric, double peak)
    {
        var start = Now.AddDays(-7);
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(start.AddSeconds(-1), 900, 120, 99));
        var older = Sample(start.AddDays(1).AddSeconds(15), 250, 108, 79);
        archive.Add(older);
        var background = new ResourceTrendArchive();
        background.Add(older);
        background.Add(Sample(Now.AddDays(-2).AddSeconds(15), 120, 87, 60));
        var plots = new List<AiReplyChart>();

        var (snapshot, _) = await AiHistorySkill.CaptureAsync(null, Now, TimeZoneInfo.Utc, [], archive,
            readBackgroundTrends: _ => Task.FromResult(background), intervalStart: start, intervalEnd: Now,
            peakMetric: (AiSkillMetric)metric, addChart: plots.Add);

        var chart = plots.Single();
        Assert.That(chart.Metric, Is.EqualTo((AiChartMetric)chartMetric));
        Assert.That((chart.Start, chart.End), Is.EqualTo((start, Now)));
        Assert.That(chart.Points, Has.Length.EqualTo(2));
        Assert.That(chart.Points[0].Value, Is.EqualTo(peak));
        Assert.That(chart.Points.All(point => point.StartsSegment), Is.True);
        Assert.That(chart.BucketMinutes, Is.GreaterThan(1));
        Assert.That(chart.IsValid(), Is.True);
        var coverage = Strings.Format(Strings.AiHistoryDurationCoverage, "0:00:08", "167:59:52");
        Assert.That(chart.Coverage, Does.Contain(coverage));
        Assert.That(snapshot, Does.Contain(coverage));
        var view = new AiChartView(chart);
        Assert.That(view.Rows[0].DisplayValue, Does.Contain(chart.Metric == AiChartMetric.PagingReads
            ? Strings.CaptureReadsPerSecond : "%"));
        Assert.That(view.TimelineScale.Top, Is.GreaterThanOrEqualTo(peak));
    }

    [Test]
    public async Task GpuChartBreaksAcrossAdaptersWithTheSameDisplayName()
    {
        var before = Sample(Now.AddMinutes(-2).AddSeconds(10), 10, 50, 40);
        var after = Sample(Now.AddMinutes(-1).AddSeconds(10), 10, 50, 55, "different-adapter");
        var charts = new List<AiReplyChart>();
        await AiHistorySkill.CaptureAsync(null, Now, TimeZoneInfo.Utc, [before, after], new ResourceTrendArchive(),
            lookbackMinutes: 4, peakMetric: AiSkillMetric.Gpu, addChart: charts.Add);
        Assert.That(charts.Single().Points.Select(point => point.StartsSegment), Is.EqualTo(new[] { true, true }));
    }

    internal static MonitorSample Sample(DateTimeOffset time, double paging, ulong committed, double gpu,
        string adapter = "private-adapter-id") =>
        new(time, 42, [], 0)
        {
            IntervalSeconds = 4,
            Resources = new()
            {
                PagingReadsPerSecond = paging, CommittedBytes = committed, CommitLimitBytes = 100,
                GpuPercent = gpu, GpuName = "Test graphics", GpuId = adapter
            }
        };
}

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void AskAiWeeklyResourceChartsReuseOneArchiveAndOneCloudReview()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        var archive = new ResourceTrendArchive();
        archive.Add(AiWeeklyResourceHistoryTests.Sample(DateTimeOffset.UtcNow.AddDays(-6), 18, 73, 61));
        var reads = 0;
        using var handler = new UsageReplyHandler(answer: "WinMon recorded these resource peaks.");
        using var http = new HttpClient(handler);

        var pending = window.AskAi.AskAiAsync("Plot paging, memory commit, and GPU utilization over the last seven days",
            new AiClient(http, http), _ => "fixture", readBackgroundTrends: _ =>
            {
                reads++;
                return Task.FromResult(archive);
            });

        Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible), panel.Status.Text);
        Assert.That(handler.Payloads, Is.Empty);
        Assert.That(reads, Is.EqualTo(1));
        var preview = panel.ReadingValues.Text;
        Assert.That(preview, Does.Contain(Strings.DetailPagingReads).And.Contain(Strings.DetailCommittedLimit)
            .And.Contain(Strings.AiReadingsGpuEngine).And.Not.Contain("private-adapter-id"));
        panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TestDispatcher.Run(() => pending);
        Assert.That(handler.Payloads, Has.Count.EqualTo(1));
        var charts = panel.Lines[^1].Charts!.Select(view => view.Chart).ToArray();
        Assert.That(charts.Select(chart => chart.Metric),
            Is.EqualTo(new[] { AiChartMetric.PagingReads, AiChartMetric.CommitUtilization, AiChartMetric.GpuUtilization }));
        Assert.That(charts.All(chart => chart.End - chart.Start == TimeSpan.FromDays(7)), Is.True);
    }
}
