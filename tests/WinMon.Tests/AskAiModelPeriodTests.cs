using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase(AiProvider.OpenAi, true)]
    [TestCase(AiProvider.Claude, true)]
    [TestCase(AiProvider.Ollama, false)]
    public void AskAiLetsOnlyCloudModelsChooseTheReadsAndPeriod(AiProvider provider, bool cloud)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        OpenApprovalPanel(window);
        window.Preferences = (window.Preferences with { Ai = ChartProvider(provider) }).WithAiDataMode(AiDataMode.AutoApprove);
        var yesterday = DateTime.Today.AddDays(-1);
        var arguments = $$"""{"scope":"app_crashes","start":"{{yesterday:yyyy-MM-dd}}T00:00","end":"{{DateTime.Today:yyyy-MM-dd}}T00:00"}""";
        using var handler = cloud ? new ScriptedProvider(provider, Reads(arguments), Says("Done.")) : new ScriptedProvider(provider, Says("Done."));
        using var http = new HttpClient(handler);
        var periods = new List<DateTime>();

        // A German question gives the cloud model nothing but its own understanding of the period.
        FinishWindowCheck(window.AskAiAsync(cloud ? "Welche Programme sind gestern abgestürzt?" : "Did anything crash yesterday?",
            new AiClient(http, http), _ => "key", readCrashes: (start, end, _) =>
            {
                periods.AddRange([start.LocalDateTime, end.LocalDateTime]);
                return new([], new("Application", IncidentEventCoverageStatus.Complete), false, start.AddDays(-1));
            }));

        Assert.That(periods, Is.EqualTo(new[] { yesterday, DateTime.Today }));
        using var first = JsonDocument.Parse(handler.Payloads[0]);
        var content = first.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").ToString();
        Assert.That(content.Contains(string.Create(CultureInfo.InvariantCulture, $"Local time: {DateTime.Today:dddd yyyy-MM-dd}")), Is.EqualTo(cloud));
        Assert.That(first.RootElement.TryGetProperty("tools", out _), Is.EqualTo(cloud));
        if (cloud) Assert.That(handler.Payloads[1], Does.Contain($"{yesterday:yyyy-MM-dd}T00:00"), "The call is replayed as it was sent.");
        var saved = ((AiMessage[])ui.Field("_aiConversation").GetValue(window)!)[^2];
        Assert.That(saved.Content, Does.Not.Contain("Local time"));
    }

    [Test]
    public void AskAiModelPeriodsMustBeRecordedAndSupported()
    {
        var now = new DateTimeOffset(2026, 12, 18, 15, 0, 0, TimeSpan.Zero);
        AiQuestionRange? Resolve(AiDataSources source, string start, string end, string prompt = "Was war da los?",
            AiSkillMetric metric = AiSkillMetric.Cpu) => AiQuestionRange.ResolveModelRequest(
            new(source, metric, Start: start, End: end), prompt, now, TimeZoneInfo.Utc);

        var history = Resolve(AiDataSources.History, "2026-12-14T09:00", "2026-12-14T12:00");
        Assert.That((history?.HistoryStart, history?.HistoryEnd), Is.EqualTo((now.AddDays(-4).AddHours(-6), now.AddDays(-4).AddHours(-3))));
        Assert.That(Resolve(AiDataSources.History, "2026-12-11T00:00", "2026-12-18T23:59"), Is.EqualTo(
            new AiQuestionRange(HistoryStart: now.AddDays(-7), HistoryEnd: now)), "Clipped to what WinMon keeps.");
        Assert.That(Resolve(AiDataSources.NetworkTraffic, "2026-12-18T14:50", "2026-12-18T15:00", metric: AiSkillMetric.NetworkTotal), Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(Resolve(AiDataSources.History, "2026-12-18T16:00", "2026-12-18T17:00"), Is.Null, "future");
            Assert.That(Resolve(AiDataSources.History, "2026-12-18T12:00", "2026-12-18T11:00"), Is.Null, "reversed");
            Assert.That(Resolve(AiDataSources.AppCrashes, "2026-11-01T00:00", "2026-11-02T00:00"), Is.Null, "expired");
            Assert.That(Resolve(AiDataSources.Slowdown, "2026-12-15T00:00", "2026-12-18T00:00"), Is.Null, "too long");
            Assert.That(Resolve(AiDataSources.NetworkTraffic, "2026-12-17T10:00", "2026-12-17T10:10", metric: AiSkillMetric.NetworkTotal),
                Is.Null, "past traffic");
        });
        Assert.That(Resolve(AiDataSources.AppCrashes, "2026-12-19T00:00", "2026-12-20T00:00", "Which apps crashed yesterday?")?.CrashStart,
            Is.EqualTo(new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero)), "An English period replaces an unusable one.");
        Assert.That(AiQuestionRange.ResolveModelRequest(new(AiDataSources.History, HistoryMinutes: 60),
            "Wie war die CPU-Auslastung in der letzten Stunde?", now, TimeZoneInfo.Utc)?.HistoryMinutes, Is.EqualTo(60));
    }
}
