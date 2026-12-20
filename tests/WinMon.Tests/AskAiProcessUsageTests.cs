using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void AskAiComparesTwoNamedAppsUsingTheSamePeriodAndMetric()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with
        {
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        var archive = new UsageArchive(TimeZoneInfo.Local);
        archive.Add(new MonitorSample(new DateTimeOffset(DateTime.Today.AddHours(12)), 80,
            [new(1, 1, "chrome", 60), new(2, 1, "edge", 20)], 0)
            { IntervalSeconds = 1, IntervalCpuTicks = 10 * TimeSpan.TicksPerSecond });
        window.DailyUsageArchive = archive;
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);

        FinishWindowCheck(window.AskAiAsync("How much CPU did Chrome use today, and how much CPU did Edge use today?",
            new AiClient(http, http), _ => null));

        Assert.That(handler.Payloads, Has.Count.EqualTo(1), panel.Status.Text);
        var snapshot = ((AiChatLine[])panel.Transcript.ItemsSource)[^1].WinMonData;
        Assert.That(snapshot, Does.Contain($"chrome · {Strings.UsageCpuTime}: {UsageText.CpuTime(6 * TimeSpan.TicksPerSecond)}")
            .And.Contain($"edge · {Strings.UsageCpuTime}: {UsageText.CpuTime(2 * TimeSpan.TicksPerSecond)}"));
    }

    [TestCase("M/d/yyyy", true)]
    [TestCase("yyyy-MM-dd", true)]
    [TestCase("M/d/yyyy", false)]
    [SetCulture("en-US")]
    public void AskAiDatedAppUsageReadsOnlyTheRequestedArchiveDay(string format, bool retained)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        var requested = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-2).AddHours(12), TimeSpan.Zero);
        var archive = new UsageArchive(TimeZoneInfo.Utc);
        if (retained) Add(requested, 70);
        Add(requested.AddDays(1), 20);
        window.DailyUsageArchive = archive;

        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        var question = $"How much CPU did csc use on {requested.ToString(format, CultureInfo.InvariantCulture)}?";
        FinishWindowCheck(window.AskAiAsync(question, new AiClient(http, http), _ => null));

        if (!retained)
        {
            Assert.That(handler.Payloads, Is.Empty);
            Assert.That(panel.Status.Text, Is.EqualTo(Strings.AiUsageUnavailable));
            return;
        }
        using var request = JsonDocument.Parse(handler.Payloads.Single());
        Assert.That(request.RootElement.TryGetProperty("tools", out _), Is.False);
        var reply = ((AiChatLine[])panel.Transcript.ItemsSource)[^1];
        var usage = $"csc · {Strings.UsageCpuTime}: ";
        Assert.That(reply.WinMonData, Does.Contain(usage + UsageText.CpuTime(7 * TimeSpan.TicksPerSecond))
            .And.Not.Contain(usage + UsageText.CpuTime(2 * TimeSpan.TicksPerSecond)));

        void Add(DateTimeOffset timestamp, double cpu) => archive.Add(
            new MonitorSample(timestamp, cpu, [new(1234, 10, "csc", cpu)], 0)
            {
                IntervalSeconds = 1, IntervalCpuTicks = 10 * TimeSpan.TicksPerSecond
            });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AskAiProcessUsageSuppliesReadingsWithoutAnOllamaToolCall(bool resume)
    {
        const string question = "Tell me about my processes usage?";
        const string processName = "AskAiProcessUsageFixture";
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = !resume,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        if (resume)
        {
            FinishWindowCheck(window.AskAiAsync(question, client, _ => null,
                () => throw new InvalidOperationException("A disabled data switch allowed a read.")));
            window.Preferences = window.Preferences with { AllowWinMonData = true };
        }

        FinishWindowCheck(window.AskAiAsync(resume ? "Proceed" : question, client, _ => null, () =>
            new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), 29,
                [new ProcessUsage(1234, 1, processName, 23)], 0) { IntervalSeconds = 1 }));

        Assert.That(handler.Payloads, Has.Count.EqualTo(resume ? 2 : 1));
        using var request = JsonDocument.Parse(handler.Payloads[^1]);
        Assert.That(request.RootElement.TryGetProperty("tools", out _), Is.False);
        var prompt = request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        Assert.That(prompt, Does.Contain(processName).And.Contain("23.0%"));
        if (resume)
            Assert.That(prompt, Does.Contain("Answer the user's previous question now"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AskAiTwelveHourCpuRankingKeepsTheMetricAndShowsCoverage(bool hasInitialReadings)
    {
        const string question = "What as top cpu user over last 12 hours?";
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        var end = RollingUsageArchive.CompletedMinuteEnd(DateTimeOffset.UtcNow);
        using var handler = new UsageReplyHandler(answer: "Here is the recorded CPU ranking.");
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        if (hasInitialReadings) RecordUsage();
        FinishWindowCheck(window.AskAiAsync(question, client, _ => null));
        if (!hasInitialReadings)
        {
            Assert.That(handler.Payloads, Is.Empty);
            var reply = ((AiChatLine[])panel.Transcript.ItemsSource)[^1];
            Assert.That(reply.Text, Does.Contain(Strings.Format(Strings.AiHistoryDurationCoverage, "0:00:00", "12:00:00")));
            RecordUsage();
        }
        else
        {
            Assert.That(handler.Payloads, Has.Count.EqualTo(1));
            AssertSnapshot();
        }

        FinishWindowCheck(window.AskAiAsync("check last 12 hour usage", client, _ => null));
        Assert.That(handler.Payloads, Has.Count.EqualTo(hasInitialReadings ? 2 : 1));
        using var request = JsonDocument.Parse(handler.Payloads[^1]);
        Assert.That(request.RootElement.TryGetProperty("tools", out _), Is.False);
        var prompt = request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        Assert.That(prompt, Does.Contain("Show top apps by CPU time over last 12 hour"));
        AssertSnapshot();

        void AssertSnapshot()
        {
            var snapshot = ((AiChatLine[])panel.Transcript.ItemsSource)[^1].WinMonData;
            Assert.That(snapshot, Does.Contain(Window(end))
                .Or.Contain(Window(RollingUsageArchive.CompletedMinuteEnd(DateTimeOffset.UtcNow))));
            Assert.That(snapshot, Does.Contain(Strings.Format(Strings.AiHistoryDurationCoverage, "0:00:04", "11:59:56"))
                .And.Contain("RecentCpuApp").And.Not.Contain("OutsideTwelveHours"));
        }

        static string Window(DateTimeOffset end) =>
            Strings.Format(Strings.AiHistoryWindow, AiSkillData.Timestamp(end.AddHours(-12)), AiSkillData.Timestamp(end));

        void RecordUsage()
        {
            var history = new UsageHistory();
            Add(end.AddHours(-13), "OutsideTwelveHours");
            Add(end.AddHours(-2), "RecentCpuApp");
            window.RollingUsageForFixture.Capture(history, end);

            void Add(DateTimeOffset at, string name) => history.Add(new MonitorSample(at, 80, [new(10, 1, name, 80)], 0)
            {
                IntervalSeconds = 4,
                IntervalCpuTicks = TimeSpan.TicksPerSecond * 4
            });
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AskAiLastDayUsesRetainedIntervalsWithoutSubstitutingCalendarTotals(bool hasRecentUsage)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        var archive = new UsageArchive(TimeZoneInfo.Utc);
        var now = DateTimeOffset.UtcNow;
        archive.Add(new MonitorSample(now.UtcDateTime.Date.AddHours(-12), 90, [new ProcessUsage(10, 1, "CalendarOnlyApp", 90)], 0)
            { IntervalSeconds = 1, IntervalCpuTicks = TimeSpan.TicksPerSecond * 10 });
        window.DailyUsageArchive = archive;
        if (hasRecentUsage)
        {
            var apps = Enumerable.Range(1, 6)
                .Select(index => new ProcessUsage(index, 1, $"RetainedApp{index}", 7 - index)).ToArray();
            var detailedHistory = new UsageHistory();
            var end = RollingUsageArchive.CompletedMinuteEnd(now.AddHours(-23));
            detailedHistory.Add(new MonitorSample(end, 30, apps, 0)
                { IntervalSeconds = 60, IntervalCpuTicks = TimeSpan.TicksPerSecond * 60 });
            window.RollingUsageForFixture.Capture(detailedHistory, end);
        }

        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        FinishWindowCheck(window.AskAiAsync("Give me top 5 apps over last day", new AiClient(http, http), _ => null));

        if (!hasRecentUsage)
        {
            Assert.That(handler.Payloads, Is.Empty);
            return;
        }
        using var request = JsonDocument.Parse(handler.Payloads.Single());
        Assert.That(request.RootElement.TryGetProperty("tools", out _), Is.False);
        var prompt = request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        Assert.That(prompt, Does.Contain(Strings.UsagePeriodPartial)
            .And.Contain("RetainedApp1").And.Contain("RetainedApp5")
            .And.Not.Contain("RetainedApp6").And.Not.Contain("CalendarOnlyApp"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AskAiPerformanceOverviewAndRecent24UseSnapshotsWithoutModelTools(bool startWithData)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = startWithData,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        FinishWindowCheck(window.AskAiAsync("Is my computer performing okay? Anything I should changes?", client, _ => null,
            () => startWithData ? new MonitorSample(DateTimeOffset.UtcNow.AddSeconds(-1), 43, [], 0)
            {
                Resources = new ResourceSample { DiskName = "C:", DiskResponseSeconds = 0.017 }
            } : throw new InvalidOperationException("Data was disabled for the initial question.")));
        using var liveRequest = JsonDocument.Parse(handler.Payloads.Single());
        Assert.That(liveRequest.RootElement.TryGetProperty("tools", out _), Is.False);
        var livePrompt = liveRequest.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        if (startWithData)
            Assert.That(livePrompt, Does.Contain("43%").And.Contain(Strings.AiSystemHealth));

        window.Preferences = window.Preferences with { AllowWinMonData = true };
        var retained = new ResourceTrendArchive();
        retained.Add(new MonitorSample(DateTimeOffset.UtcNow.AddHours(-23), 76, [], 0)
            { IntervalSeconds = 1 });
        FinishWindowCheck(window.AskAiAsync("recent 24", client, _ => null,
            readBackgroundTrends: _ => Task.FromResult(retained), readCrashes: (start, _, _) =>
                new CrashEventResult([], new("Application", IncidentEventCoverageStatus.Complete), false, start.AddDays(-1))));
        using var dayRequest = JsonDocument.Parse(handler.Payloads[1]);
        Assert.That(dayRequest.RootElement.TryGetProperty("tools", out _), Is.False);
        var dayPrompt = dayRequest.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        Assert.That(dayPrompt, Does.Contain("76.0%").And.Contain(Strings.AiCrashNoEvents));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AskAiServiceAdviceUsesSharedHostReadingsWithoutModelTools(bool resume)
    {
        const string question = "Is there any services I should disable?";
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = !resume,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        if (resume)
        {
            FinishWindowCheck(window.AskAiAsync(question, client, _ => null));
            window.Preferences = window.Preferences with { AllowWinMonData = true };
        }

        var host = new ProcessUsage(123, 1, "svchost.exe", 14.5);
        var sample = new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), 18, [host], 0);
        ServiceObservation[] services = [new("Alpha", "Alpha service", 4, 123, 0), new("Beta", "Beta service", 4, 123, 0)];
        window.Session.Record(sample, sample, new ServiceFrame(sample, [new("shared", services, host, [host])]));

        FinishWindowCheck(window.AskAiAsync(resume ? "proceed" : question, client, _ => null));

        Assert.That(handler.Payloads, Has.Count.EqualTo(resume ? 2 : 1));
        using var request = JsonDocument.Parse(handler.Payloads[^1]);
        Assert.That(request.RootElement.TryGetProperty("tools", out _), Is.False);
        var prompt = request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        Assert.That(prompt, Does.Contain(Strings.Format(Strings.SharedServiceHost, "svchost.exe", 123))
            .And.Contain("Alpha service, Beta service").And.Contain("14.5%")
            .And.Contain("a usage snapshot cannot establish whether a service is safe to disable"));
        if (resume)
            Assert.That(prompt, Does.Contain("Answer the user's previous question now"));
    }

    [TestCase(null, true)]
    [TestCase("I can help check for performance issues. To get a snapshot of system performance, I'll run the system_health skill. Please wait for the results.", true)]
    [TestCase("CPU is at 43% in this snapshot, so it is not saturated at the time of the reading.", false)]
    public void AskAiPerformanceOverviewPreservesReadingsAndShowsCompletedAnalysis(string? answer, bool fallback)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var panel = OpenApprovalPanel(ui.Window);
        ui.Window.Preferences = ui.Window.Preferences with
        {
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        using var handler = new UsageReplyHandler(unusable: answer is null, answer: answer);
        using var http = new HttpClient(handler);
        FinishWindowCheck(ui.Window.AskAiAsync("Do you see any performance issues?",
            new AiClient(http, http), _ => null, () =>
                new MonitorSample(DateTimeOffset.UtcNow.AddSeconds(-1), 43, [], 0)
                {
                    Resources = new ResourceSample { DiskName = "C:", DiskResponseSeconds = 0.017 }
                }));

        Assert.That(handler.Payloads, Has.Count.EqualTo(answer is null ? 2 : 1));
        using var request = JsonDocument.Parse(handler.Payloads[0]);
        Assert.That(request.RootElement.TryGetProperty("tools", out _), Is.False);
        var prompt = request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        Assert.That(prompt, Does.Contain("43%").And.Contain(Strings.AiSystemHealth));
        Assert.That(panel.Transcript.ItemsSource, Is.InstanceOf<AiChatLine[]>());
        var reply = ((AiChatLine[])panel.Transcript.ItemsSource)[^1];
        Assert.That(reply.Text, Is.EqualTo(fallback ? Strings.Format(Strings.AiReadingsWithoutAnalysis, Strings.AiDataUsed) : answer));
        Assert.That(reply.WinMonData, Does.Contain("43%").And.Contain(Strings.AiSystemHealth));
        if (fallback)
            Assert.That(reply.Speaker, Is.EqualTo(Strings.AskAi));
    }

    private sealed class UsageReplyHandler(bool unusable = false, string? answer = null) : HttpMessageHandler
    {
        internal List<string> Payloads { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Payloads.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            var update = JsonSerializer.Serialize(new
            {
                choices = new[] { new { delta = new { content = answer ?? "Would you like to proceed?" } } }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(unusable ? "data: [DONE]" : $"data: {update}\n\ndata: [DONE]")
            };
        }
    }
}
