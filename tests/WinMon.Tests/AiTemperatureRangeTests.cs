using System.Net.Http;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

[SetCulture("en-US")]
[TestFixture("CPU")]
[TestFixture("GPU")]
public sealed class AiTemperatureRangeTests(string device)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 18, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time");

    private AiSkillMetric Metric => device == "CPU" ? AiSkillMetric.CpuTemperature : AiSkillMetric.GpuTemperature;
    private string ExpectedTemperature => device == "CPU" ? "65.0 °C" : "72.0 °C";

    [TestCase("over last week", "2026-12-06T06:00Z", "2026-12-13T06:00Z")]
    [TestCase("over last 7 days", "2026-12-12T18:00Z", "2026-12-19T18:00Z")]
    [TestCase("over last day", "2026-12-18T18:00Z", "2026-12-19T18:00Z")]
    [TestCase("over last 24 hours", "2026-12-18T18:00Z", "2026-12-19T18:00Z")]
    [TestCase("yesterday", "2026-12-18T06:00Z", "2026-12-19T06:00Z")]
    [TestCase("today", "2026-12-19T06:00Z", "2026-12-19T18:00Z")]
    public void RoutesTemperatureAndResolvesTheRequestedWindow(string period, string start, string end)
    {
        var range = Resolve($"{device.ToLowerInvariant()} temp {period}", Now);
        Assert.That(range.HistoryStart ?? Now.AddMinutes(-range.HistoryMinutes!.Value),
            Is.EqualTo(DateTimeOffset.Parse(start)));
        Assert.That(range.HistoryEnd ?? Now, Is.EqualTo(DateTimeOffset.Parse(end)));
    }

    [TestCase(3, 9, 23)]
    [TestCase(11, 2, 25)]
    public void YesterdayUsesLocalMidnightsAcrossDaylightSavingChanges(int month, int day, int hours)
    {
        var now = new DateTimeOffset(2026, month, day, 18, 0, 0, TimeSpan.Zero);
        var range = Resolve($"{device} temp yesterday", now);
        Assert.That(range.HistoryEnd - range.HistoryStart, Is.EqualTo(TimeSpan.FromHours(hours)));
    }

    [TestCase("What about yesterday?", "yesterday")]
    [TestCase("And today?", "today")]
    [TestCase("show me the last 7 days", "last 7 days")]
    [TestCase("last week", "last week")]
    [TestCase("last day", "last day")]
    [TestCase("last 24 hours", "last 24 hours")]
    public void RangeOnlyFollowUpsKeepTheTemperatureMetricAcrossTurns(string prompt, string expectedRange)
    {
        AiMessage[] prior =
        [
            new("user", $"{device} temp over last week"), new("assistant", "Weekly readings"),
            new("user", "and today?"), new("assistant", "No readings")
        ];
        var question = AiDataIntent.HistoryRangeFollowUp(prompt, prior);
        Assert.That(question, Is.EqualTo($"{device} temperature {expectedRange}"));
        _ = Resolve(question!, Now);
    }

    [Test]
    public void RangeOnlyFollowUpStopsAtAnUnrelatedQuestion()
    {
        AiMessage[] prior =
        [
            new("user", $"{device} temp today"), new("assistant", "Temperature readings"),
            new("user", "Show memory pressure"), new("assistant", "Memory readings")
        ];
        Assert.That(AiDataIntent.HistoryRangeFollowUp("yesterday?", prior), Is.Null);
    }

    [Test]
    public void RangeOnlyFollowUpCanSwitchFromAPointReadingToADay()
    {
        var question = $"Show recorded readings for {device} temperature yesterday at 14:30";
        Assert.That(AiDataIntent.Identify(question).HistoryTime, Is.EqualTo("yesterday 14:30"));
        AiMessage[] prior = [new("user", question), new("assistant", "Temperature near 14:30")];
        Assert.That(AiDataIntent.HistoryRangeFollowUp("Yesterday?", prior), Is.EqualTo($"{device} temperature Yesterday"));
    }

    [TestCase("over last week and yesterday")]
    [TestCase("over last month")]
    public void UnsupportedOrConflictingRangesRequireClarification(string period)
    {
        var question = $"{device} temp {period}";
        var request = AiDataIntent.IdentifyRequests(question).Single();
        Assert.That(request.Metric, Is.EqualTo(Metric));
        Assert.That(AiQuestionRange.Resolve(request, question, Now, Zone), Is.Null);
    }

    [Test]
    public void ModelRequestedTemperatureHistoryUsesTheSameCalendarBounds()
    {
        var question = $"{device} temp last week";
        var request = new AiSkillRequest(AiDataSources.History, Metric, HistoryInterval: true);
        Assert.That(AiQuestionRange.Resolve(request, question, Now, Zone), Is.EqualTo(Resolve(question, Now)));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task WeeklyHistoryReportsTheRequestedRangeAndActualCoverage(bool retained)
    {
        var range = Resolve($"{device} temp over last 7 days", Now);
        var archive = new ResourceTrendArchive();
        if (retained) archive.Add(Sample(Now.AddDays(-6)));
        MonitorSample[] samples = retained ? [Sample(Now.AddHours(-2))] : [];
        var charts = new List<AiReplyChart>();
        var (context, status) = await AiHistorySkill.CaptureAsync(null, Now, Zone, [], archive,
            readBackgroundSamples: _ => Task.FromResult<IReadOnlyList<MonitorSample>>(samples),
            peakMetric: Metric, intervalStart: range.HistoryStart, intervalEnd: range.HistoryEnd, addChart: charts.Add);

        Assert.That(context ?? status, Does.Contain(Strings.Format(Strings.AiHistoryWindow,
            "2026-12-12 12:00:00 -06:00", "2026-12-19 12:00:00 -06:00")));
        if (retained)
        {
            Assert.That(context, Does.Contain(Strings.Format(Strings.AiHistoryDurationCoverage, "0:00:08", "167:59:52"))
                .And.Contain(ExpectedTemperature).And.Not.Contain(device == "CPU" ? "72.0 °C" : "65.0 °C"));
            var chart = charts.Single();
            Assert.That((chart.Start, chart.End), Is.EqualTo((range.HistoryStart, range.HistoryEnd)));
            Assert.That(chart.BucketMinutes, Is.GreaterThan(1));
            Assert.That(chart.Coverage, Does.Contain(Strings.Format(Strings.AiHistoryDurationCoverage, "0:00:08", "167:59:52")));
            Assert.That(chart.Points.Select(point => (point.Value, point.StartsSegment)), Is.EqualTo(
                Enumerable.Repeat((device == "CPU" ? 65d : 72d, true), 2)));
        }
        else
        {
            Assert.That(context, Is.Null);
            Assert.That(status, Does.Contain(Strings.Format(Strings.AiHistoryDurationCoverage, "0:00:00", "168:00:00")));
            Assert.That(charts, Is.Empty);
        }
    }

    internal static MonitorSample Sample(DateTimeOffset timestamp)
    {
        var sample = AiHistorySkillTests.TemperatureSample(timestamp, 72, 4);
        return sample with
        {
            Resources = sample.Resources with
            {
                CpuTemperature = new(Guid.Empty, "private-hardware", "CPU", "private-sensor", "Package", 65, "fixture")
            }
        };
    }

    private AiQuestionRange Resolve(string question, DateTimeOffset now)
    {
        var request = AiDataIntent.IdentifyRequests(question).Single();
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.History));
        Assert.That(request.Metric, Is.EqualTo(Metric));
        var range = AiQuestionRange.Resolve(request, question, now, Zone);
        Assert.That(range, Is.Not.Null);
        return range!.Value;
    }
}

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase("CPU", "65.0 °C")]
    [TestCase("GPU", "72.0 °C")]
    [SetCulture("en-US")]
    public void AskAiTemperatureFollowUpReadsTheNewWindowAfterAnEmptyReply(string device, string temperature)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        var yesterdayNoon = DateTime.SpecifyKind(DateTime.Today.AddHours(-12), DateTimeKind.Local);
        var trends = new ResourceTrendArchive();
        trends.Add(AiTemperatureRangeTests.Sample(new DateTimeOffset(yesterdayNoon)));
        using var handler = new UsageReplyHandler(answer: $"{device} temperature readings");
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);

        Ask($"{device} temp today");
        Assert.That(handler.Payloads, Is.Empty);
        Assert.That(((AiChatLine[])panel.Transcript.ItemsSource)[^1].Text,
            Does.Contain("0:00:00").And.Contain(Strings.AiHistoryNoReadings));

        Ask("what about yesterday?");
        using var request = JsonDocument.Parse(handler.Payloads.Single());
        Assert.That(request.RootElement.TryGetProperty("tools", out _), Is.False);
        var prompt = request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        Assert.That(prompt, Does.Contain($"{device} temperature yesterday").And.Contain(temperature));
        Assert.That(((AiChatLine[])panel.Transcript.ItemsSource)[^1].WinMonData,
            Does.Contain(AiHistorySkill.Stamp(new DateTimeOffset(DateTime.Today), TimeZoneInfo.Local))
                .And.Contain("0:00:04"));

        void Ask(string question) => FinishWindowCheck(window.AskAiAsync(question, client, _ => null,
            readBackgroundTrends: _ => Task.FromResult(trends)));
    }
}
