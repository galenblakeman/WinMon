using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

[SetCulture("en-US")]
[TestFixture("disk latency")]
[TestFixture("secondary disk latency")]
public sealed class AiDiskLatencyRangeTests(string topic)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 18, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time");
    private AiSkillMetric Metric => topic.StartsWith("secondary", StringComparison.Ordinal)
        ? AiSkillMetric.SecondaryDiskLatency : AiSkillMetric.DiskLatency;

    [TestCase("over last week", "2026-12-06T06:00Z", "2026-12-13T06:00Z")]
    [TestCase("over last 7 days", "2026-12-12T18:00Z", "2026-12-19T18:00Z")]
    [TestCase("over last day", "2026-12-18T18:00Z", "2026-12-19T18:00Z")]
    [TestCase("over last 24 hours", "2026-12-18T18:00Z", "2026-12-19T18:00Z")]
    [TestCase("yesterday", "2026-12-18T06:00Z", "2026-12-19T06:00Z")]
    [TestCase("today", "2026-12-19T06:00Z", "2026-12-19T18:00Z")]
    public void ResolvesTheDiskAndRequestedWindow(string period, string start, string end)
    {
        var range = Resolve($"{topic} {period}");
        Assert.That(range.HistoryStart ?? Now.AddMinutes(-range.HistoryMinutes!.Value), Is.EqualTo(DateTimeOffset.Parse(start)));
        Assert.That(range.HistoryEnd ?? Now, Is.EqualTo(DateTimeOffset.Parse(end)));
    }

    [TestCase("What about yesterday?", "yesterday")]
    [TestCase("And today?", "today")]
    [TestCase("last week", "last week")]
    [TestCase("show me the last 7 days", "last 7 days")]
    [TestCase("last day", "last day")]
    [TestCase("last 24 hours", "last 24 hours")]
    public void RangeFollowUpsKeepTheDisk(string prompt, string period)
    {
        AiMessage[] chat =
        [
            new("user", "GPU temp today"),
            new("assistant", "Temperature readings"),
            new("user", $"Show {topic}"),
            new("assistant", "Current disk reading"),
            new("user", "last week"),
            new("assistant", "Weekly readings")
        ];
        Assert.That(AiDataIntent.Identify($"Show {topic}").Sources, Is.EqualTo(AiDataSources.SystemHealth));
        var question = AiDataIntent.HistoryRangeFollowUp(prompt, chat);
        Assert.That(question, Is.EqualTo($"{topic} {period}"));
        _ = Resolve(question!);
    }

    [Test]
    public void ModelRequestedDiskHistoryUsesTheSameCalendarBounds()
    {
        var question = $"{topic} last week";
        var request = new AiSkillRequest(AiDataSources.History, Metric, HistoryInterval: true);
        Assert.That(AiQuestionRange.Resolve(request, question, Now, Zone), Is.EqualTo(Resolve(question)));
    }

    [Test]
    public async Task WeeklyHistoryCountsOverlappingSourcesOnceAndKeepsDiskPeaks()
    {
        var range = Resolve($"{topic} over last 7 days");
        var old = Sample(Now.AddDays(-6).AddSeconds(15));
        var recent = Sample(Now.AddHours(-2).AddSeconds(15));
        var trends = new ResourceTrendArchive();
        trends.Add(old);
        var charts = new List<AiReplyChart>();
        var (context, _) = await AiHistorySkill.CaptureAsync(null, Now, Zone, [old, recent], trends,
            peakMetric: Metric, intervalStart: range.HistoryStart, intervalEnd: range.HistoryEnd, addChart: charts.Add);

        var value = Metric == AiSkillMetric.DiskLatency ? "4.0 ms" : "13.0 ms";
        var other = Metric == AiSkillMetric.DiskLatency ? "13.0 ms" : "4.0 ms";
        Assert.That(context, Does.Contain(Strings.Format(Strings.AiHistoryWindow,
                "2026-12-12 12:00:00 -06:00", "2026-12-19 12:00:00 -06:00"))
            .And.Contain(Strings.Format(Strings.AiHistoryDurationCoverage, "0:00:08", "167:59:52"))
            .And.Contain(value).And.Not.Contain(other));
        var chart = charts.Single();
        Assert.That((chart.Start, chart.End), Is.EqualTo((range.HistoryStart, range.HistoryEnd)));
        Assert.That(chart.BucketMinutes, Is.GreaterThan(1));
        Assert.That(chart.Coverage, Does.Contain(Strings.Format(Strings.AiHistoryDurationCoverage, "0:00:08", "167:59:52")));
        Assert.That(chart.Points.Select(point => (point.Value, point.StartsSegment)),
            Is.EqualTo(Enumerable.Repeat((Metric == AiSkillMetric.DiskLatency ? 4d : 13d, true), 2)));
    }

    internal static MonitorSample Sample(DateTimeOffset at) => new(at, null, [], 0)
    {
        IntervalSeconds = 4,
        Resources = new ResourceSample
        {
            DiskName = "C:", DiskResponseSeconds = 0.004,
            SecondaryDiskName = "D:", SecondaryDiskResponseSeconds = 0.013
        }
    };

    private AiQuestionRange Resolve(string question)
    {
        var request = AiDataIntent.IdentifyRequests(question).Single();
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.History));
        Assert.That(request.Metric, Is.EqualTo(Metric));
        var range = AiQuestionRange.Resolve(request, question, Now, Zone);
        Assert.That(range, Is.Not.Null);
        return range!.Value;
    }
}

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [SetCulture("en-US")]
    public void AskAiChartPlotsBothDiskLatenciesAcrossProviders([Values] AiProvider provider)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = (window.Preferences with { Ai = ChartProvider(provider) }).WithAiDataMode(AiDataMode.Review);
        var trends = new ResourceTrendArchive();
        var start = RollingUsageArchive.CompletedMinuteEnd(DateTimeOffset.UtcNow).AddMinutes(-6).AddSeconds(20);
        var sample = AiDiskLatencyRangeTests.Sample(start);
        trends.Add(sample with
        {
            Resources = sample.Resources with { DiskResponseSeconds = 0, SecondaryDiskResponseSeconds = null }
        });
        trends.Add(sample with { Timestamp = start.AddMinutes(1) });
        trends.Add(sample with { Timestamp = start.AddMinutes(3) });
        using var handler = new ChartReplyHandler(provider, "Here are the recorded disk response times.\n[[chart:primary-disk-latency]]");
        using var http = new HttpClient(handler);

        const string question = "Plot primary and secondary disk latency over the last hour";
        Assert.That(AiDataIntent.IdentifyRequests(question).Select(request => request.Metric), Is.EqualTo(new[]
            { AiSkillMetric.DiskLatency, AiSkillMetric.SecondaryDiskLatency }));
        var pending = window.AskAiAsync(question, new AiClient(http, http), _ => "fixture",
            readBackgroundTrends: _ => Task.FromResult(trends));
        if (window.Preferences.Ai.IsCloud)
        {
            Assert.That(handler.Payload, Is.Null);
            Assert.That(panel.ReadingValues.Text, Does.Contain("4.0 ms").And.Contain("13.0 ms").And.Not.Contain("[[chart:"));
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        FinishWindowCheck(pending);

        Assert.That(handler.Payload, Is.Not.Null, panel.Status.Text);
        Assert.That(handler.Payload!.Contains("[[chart:primary-disk-latency]]", StringComparison.Ordinal) &&
            handler.Payload.Contains("[[chart:secondary-disk-latency]]", StringComparison.Ordinal), Is.True);
        var reply = ((AiChatLine[])panel.Transcript.ItemsSource)[^1];
        var views = reply.Charts!;
        Assert.That(views.Select(view => view.Chart.Metric), Is.EqualTo(new[]
            { AiChartMetric.PrimaryDiskLatency, AiChartMetric.SecondaryDiskLatency }));
        Assert.That(views[0].Chart.Points.Select(point => (point.Value, point.StartsSegment)),
            Is.EqualTo(new[] { (0d, true), (4d, false), (4d, true) }));
        Assert.That(views[1].Chart.Points.Select(point => (point.Value, point.StartsSegment)),
            Is.EqualTo(new[] { (13d, true), (13d, true) }));
        Assert.That(views[1].TopTick, Is.EqualTo("20 ms"));
        Assert.That(views[1].Rows[0].Description, Does.Contain("D:").And.Contain("13 ms"));
    }

    [TestCase("disk latency", "4.0 ms")]
    [TestCase("secondary disk latency", "13.0 ms")]
    [SetCulture("en-US")]
    public void AskAiDiskLatencyFollowUpReadsTheSelectedDiskAfterAnEmptyReply(string topic, string value)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        var today = DateTime.Today;
        var trends = new ResourceTrendArchive();
        trends.Add(AiDiskLatencyRangeTests.Sample(new DateTimeOffset(today.AddHours(-12))));
        using var handler = new UsageReplyHandler(answer: "Here are the recorded latency peaks.");
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);

        Ask($"{topic} today");
        Assert.That(handler.Payloads, Is.Empty);
        Assert.That(((AiChatLine[])panel.Transcript.ItemsSource)[^1].Text,
            Does.Contain("0:00:00").And.Contain(Strings.AiHistoryNoReadings));

        Ask("what about yesterday?");
        using var request = JsonDocument.Parse(handler.Payloads.Single());
        Assert.That(request.RootElement.TryGetProperty("tools", out _), Is.False);
        var prompt = request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        Assert.That(prompt, Does.Contain($"{topic} yesterday").And.Contain(value));
        Assert.That(((AiChatLine[])panel.Transcript.ItemsSource)[^1].WinMonData,
            Does.Contain(AiHistorySkill.Stamp(new DateTimeOffset(today), TimeZoneInfo.Local)).And.Contain("0:00:04"));

        void Ask(string question) => FinishWindowCheck(window.AskAiAsync(question, client, _ => null,
            readBackgroundTrends: _ => Task.FromResult(trends)));
    }
}
