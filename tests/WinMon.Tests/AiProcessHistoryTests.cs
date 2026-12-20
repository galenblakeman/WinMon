using System.Net.Http;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiProcessHistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 18, 0, 0, TimeSpan.Zero);

    [TestCase("What was PID 14556 doing in the last 10 minutes?", 14556, null, 10)]
    [TestCase("Show process history for chrome.exe from 17:30 to 17:55 today", null, "chrome.exe", 25)]
    [TestCase("Show csc.exe process history over the last hour", null, "csc.exe", 60)]
    public void ResolvesTheTargetAndRequestedRange(string question, int? pid, string? executable, int minutes)
    {
        var request = AiDataIntent.IdentifyRequests(question).Single();
        Assert.That(request, Is.EqualTo(new AiSkillRequest(AiDataSources.ProcessHistory, Application: executable, ProcessId: pid)));
        var range = AiQuestionRange.Resolve(request, question, Now, TimeZoneInfo.Utc);
        Assert.That(range?.HistoryEnd - range?.HistoryStart, Is.EqualTo(TimeSpan.FromMinutes(minutes)));
    }

    [Test]
    public void ReportsRecordingGapsAndSeparatesReusedPids()
    {
        var start = Now.AddSeconds(-10);
        var original = new ProcessUsage(42, 10, "OriginalProcess", 12);
        var replacement = new ProcessUsage(42, 20, "ReplacementProcess", 46);
        MonitorSample[] samples =
        [
            Sample(start.AddSeconds(-1), original with { Name = "OutsideWindow" }),
            Sample(start.AddSeconds(2), original),
            Sample(start.AddSeconds(3), original with { Name = "GapProcess" }) with { IsGap = true },
            Sample(start.AddSeconds(5), replacement with { Name = "ResourceOnlyProcess" }) with { ResourceOnly = true },
            Sample(start.AddSeconds(8), replacement) with { CompactedProcesses = 1 },
            Sample(Now, replacement with { CreationTicks = 0, Name = "UnverifiedProcess" })
        ];
        var context = AiProcessHistory.Capture(new(AiDataSources.ProcessHistory, ProcessId: 42), start, Now, samples);
        Assert.That(context, Does.Contain("OriginalProcess").And.Contain("ReplacementProcess")
            .And.Contain(Strings.AiProcessHistoryPartialInventory).And.Contain(Strings.AiProcessHistoryUnverified)
            .And.Contain($"{AiSkillData.Timestamp(start.AddSeconds(2))} – {AiSkillData.Timestamp(start.AddSeconds(7))}")
            .And.Not.Contain("GapProcess").And.Not.Contain("ResourceOnlyProcess")
            .And.Not.Contain("UnverifiedProcess").And.Not.Contain("OutsideWindow"));
    }

    [TestCase("""{"scope":"process_history","pid":42}""", true)]
    [TestCase("""{"scope":"process_history","application":"csc.exe"}""", true)]
    [TestCase("""{"scope":"process_history","pid":42,"application":"csc.exe"}""", false)]
    public void ToolRequiresExactlyOneTarget(string input, bool accepted)
    {
        using var arguments = JsonDocument.Parse(input);
        var block = JsonSerializer.SerializeToElement(new
        {
            content_block = new { type = "tool_use", id = "history", name = "read_winmon_data", input = arguments.RootElement }
        });
        var tool = new AiDataTool(AiDataSources.ProcessHistory);
        tool.ObserveClaude(block, "content_block_start");
        if (accepted)
            Assert.That(tool.Complete().Single().Request.Sources, Is.EqualTo(AiDataSources.ProcessHistory));
        else
            Assert.Throws<AiException>(() => tool.Complete());
    }

    private static MonitorSample Sample(DateTimeOffset at, ProcessUsage process) =>
        new(at, 75, [process], 0) { IntervalSeconds = 1 };
}

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void AskAiProcessHistorySendsOnlyMatchingRetainedSamples()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        var sample = new MonitorSample(DateTimeOffset.UtcNow.AddMinutes(-3), 87,
        [
            new ProcessUsage(41, 10, "csc", 55) { ImagePath = @"C:\private\csc.exe" },
            new ProcessUsage(42, 11, "OtherProcess", 30)
        ], 0) { IntervalSeconds = 1 };
        window.Session.Record(sample, sample);

        using var handler = new UsageReplyHandler(answer: "Here are the retained process observations.");
        using var http = new HttpClient(handler);
        FinishWindowCheck(window.AskAiAsync("Show process history for csc.exe over the last 10 minutes",
            new AiClient(http, http), _ => null));

        using var sent = JsonDocument.Parse(handler.Payloads.Single());
        Assert.That(sent.RootElement.TryGetProperty("tools", out _), Is.False);
        var prompt = sent.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        Assert.That(prompt, Does.Contain(Strings.AiProcessHistory).And.Contain("csc · PID 41")
            .And.Contain(Strings.Format(Strings.PercentOneDecimal, 55))
            .And.Not.Contain("OtherProcess").And.Not.Contain(@"C:\private"));
    }
}
