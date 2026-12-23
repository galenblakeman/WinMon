using System.Net.Http;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void ExplicitUsageReportCollectsFreshUsageInsteadOfReusingHistoryContext()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        OpenApprovalPanel(window);
        window.Preferences = (window.Preferences with { Ai = ChartProvider(AiProvider.OpenAi) })
            .WithAiDataMode(AiDataMode.AutoApprove);
        window.AskAi.ConversationForFixture =
        [
            new("user", "What were the resource peaks?"),
            new AiMessage("assistant", "Old history answer") { WinMonData = "UNRELATED HISTORY SNAPSHOT" }
        ];
        var end = RollingUsageArchive.CompletedMinuteEnd(DateTimeOffset.UtcNow);
        var history = new UsageHistory();
        history.Add(new MonitorSample(end.AddMinutes(-2), 40, [new ProcessUsage(10, 1, "RecentCpuApp", 40)], 0)
        {
            IntervalSeconds = 60,
            IntervalCpuTicks = TimeSpan.TicksPerSecond * 60
        });
        window.RollingUsageForFixture.Capture(history, end);
        using var provider = new ScriptedProvider(AiProvider.OpenAi, Says("Here is the requested app usage report."));
        using var http = new HttpClient(provider);

        TestDispatcher.Run(() => window.AskAi.AskAiAsync(
            "Which five apps used the most CPU in the last 12 hours? Include the resolved time range, recorded coverage, " +
            "missing time, and whether apps that have exited are included.",
            new AiClient(http, http), _ => "key"));

        using var payload = JsonDocument.Parse(provider.Payloads.Single());
        Assert.Multiple(() =>
        {
            Assert.That(payload.RootElement.TryGetProperty("tools", out _), Is.False);
            Assert.That(provider.Payloads[0], Does.Contain("RecentCpuApp").And.Not.Contain("UNRELATED HISTORY SNAPSHOT"));
        });
    }

    [Test]
    public void ExplicitCurrentSystemQuestionExcludesEarlierHistoricalAndProcessEvidence()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        window.AskAi.ConversationForFixture =
        [
            new("user", "What was the historical peak?"),
            new AiMessage("assistant", "Old answer")
            {
                WinMonData = "HISTORICAL SECRET PEAK 91% from OldProcess.exe",
                Lead = new AiLead(DateTimeOffset.UtcNow.AddMinutes(-5), CaptureMetric.Cpu, "OldProcess.exe")
            }
        ];
        var live = ApprovalSample() with
        {
            TotalCpuPercent = 12.5,
            Resources = ApprovalSample().Resources with
            {
                UsedMemoryBytes = 8UL << 30, TotalMemoryBytes = 16UL << 30,
                DiskName = "C:", DiskActivePercent = 2, SecondaryDiskName = "D:", SecondaryDiskActivePercent = 3
            }
        };
        using var provider = new ScriptedProvider(AiProvider.OpenAi, Says("Current readings summarized."));
        using var http = new HttpClient(provider);

        TestDispatcher.Run(() => window.AskAi.AskAiAsync(
            "Give current CPU, physical memory, GPU and disk activity for C and D.",
            new AiClient(http, http), _ => "key", () => live));

        Assert.That(provider.Payloads.Single(), Does.Contain("12.5%").And.Contain("C:").And.Contain("D:")
            .And.Not.Contain("HISTORICAL SECRET").And.Not.Contain("OldProcess.exe"));
    }

    [Test]
    public void CompoundJsonQuestionCollectsProcessAndSystemEvidenceInOneRequest()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        var live = ApprovalSample() with
        {
            Processes = [new ProcessUsage(31892, 1234, "WinMon.exe", 4)],
            Resources = ApprovalSample().Resources with
            {
                UsedMemoryBytes = 12UL << 30, TotalMemoryBytes = 32UL << 30
            }
        };
        const string json = "{\"pid\":31892,\"totalPhysicalGiB\":32}";
        using var provider = new ScriptedProvider(AiProvider.OpenAi, Says(json));
        using var http = new HttpClient(provider);

        TestDispatcher.Run(() => window.AskAi.AskAiAsync(
            "Find the running WinMon.exe process. Return only valid JSON with numeric pid and totalPhysicalGiB for this computer.",
            new AiClient(http, http), _ => "key", () => live));

        var payload = provider.Payloads.Single();
        Assert.That(payload, Does.Contain("WinMon.exe").And.Contain("31892").And.Contain("32 GiB"));
        using var parsed = JsonDocument.Parse(window.AskAi.ConversationForFixture[^1].Content);
        Assert.That(parsed.RootElement.GetProperty("pid").ValueKind, Is.EqualTo(JsonValueKind.Number));
        Assert.That(parsed.RootElement.GetProperty("totalPhysicalGiB").GetDouble(), Is.EqualTo(32));
    }
}
