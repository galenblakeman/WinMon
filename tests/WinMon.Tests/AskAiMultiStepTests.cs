using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    private const string OpenQuestion = "What stands out over the last hour?";
    private const string LiveRead = """{"scope":"live_performance"}""";

    [Test]
    [SetCulture("en-US")]
    public void AskAiFollowsASpikeToItsProcessAndReviewsEachRound()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        var spike = DateTimeOffset.UtcNow.AddMinutes(-20);
        window.Session.History.Add(new MonitorSample(spike, 91, [new(42, 1, "Worker.exe", 88)], 0) { IntervalSeconds = 1 });
        using var provider = new ScriptedProvider(AiProvider.OpenAi,
            Reads("""{"scope":"history","window_minutes":60}"""),
            Reads($$"""{"scope":"history","local_time":"{{spike.LocalDateTime:yyyy-MM-ddTHH:mm}}"}""",
                """{"scope":"process_history","application":"Worker.exe"}"""),
            Says("Worker caused it.\n[[chart:cpu-history]]"));
        using var http = new HttpClient(provider);

        var pending = window.AskAi.AskAiAsync(OpenQuestion, new AiClient(http, http), _ => "key",
            readBackgroundTrends: _ => Task.FromResult(new ResourceTrendArchive()));
        Assert.That(panel.ReadingValues.Text, Does.Contain("91.0%").And.Not.Contain(Strings.AiProcessHistory), panel.Status.Text);
        Assert.That(provider.Payloads, Has.Count.EqualTo(1));
        Click(panel.ApproveReadings);
        TestDispatcher.PumpUntil(() => provider.Payloads.Count == 2 && panel.ReadingPreview.Visibility == Visibility.Visible);

        Assert.That(provider.Payloads, Has.Count.EqualTo(2));
        Assert.That(provider.Payloads[1], Does.Contain("\"tools\"").And.Not.Contain(Strings.AiProcessHistory));
        Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible), panel.Status.Text);
        Assert.That(panel.ReadingValues.Text, Does.Contain(Strings.AiProcessHistory).And.Contain("42"));
        Click(panel.ApproveReadings);
        TestDispatcher.Run(() => pending);

        Assert.That(provider.Payloads, Has.Count.EqualTo(3));
        var reply = panel.Lines[^1];
        Assert.That(reply.Text.Trim(), Is.EqualTo("Worker caused it."));
        Assert.That(reply.WinMonData, Does.Contain("91.0%").And.Contain(Strings.AiProcessHistory));
        Assert.That(reply.Charts, Has.Length.EqualTo(1));
        var saved = window.AskAi.ConversationForFixture[^1];
        Assert.That(saved.SnapshotLabels, Has.Length.EqualTo(3));
        Assert.That(saved.Usage, Is.EqualTo(new AiTokenUsage(30, 6, 3, 3)));
    }

    [TestCase("Render Studio", true)]
    [TestCase("Missing App", false)]
    [SetCulture("en-US")]
    public void AskAiWatchesOnlyTheNamedAppsProcesses(string application, bool running)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        var before = new MonitorSample(DateTimeOffset.UtcNow, 60, [Studio(41, 1, 5), Studio(42, 1, 40), new(43, 1, "Other.exe", 15)], 0) { IntervalSeconds = 1 };
        window.Session.Record(before, before);
        using var provider = new ScriptedProvider(AiProvider.OpenAi,
            Reads($$"""{"scope":"sample_performance","duration_seconds":10,"application":"{{application}}"}"""), Says("Done."));
        using var http = new HttpClient(provider);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var clock = new DiagnosticClock();

        var pending = window.AskAi.AskAiAsync(OpenQuestion, new AiClient(http, http), _ => "key", requestClock: clock);
        if (running)
        {
            TestDispatcher.Run(() => clock.WaitForDelayAsync(TimeSpan.FromSeconds(10), timeout.Token, 1));
            // PID 41 now belongs to a different process of the same app.
            RaiseLiveSample(window.Session, new MonitorSample(DateTimeOffset.UtcNow, 70,
                [Studio(41, 2, 7), Studio(42, 1, 50), new(43, 1, "Other.exe", 13)], 0) { IntervalSeconds = 1 });
            clock.Advance(TimeSpan.FromSeconds(10));
        }
        TestDispatcher.PumpUntil(() => pending.IsCompleted || panel.ReadingPreview.Visibility == Visibility.Visible);
        if (!pending.IsCompleted) Click(panel.ApproveReadings);
        TestDispatcher.Run(() => pending);

        var data = panel.Lines[^1].WinMonData;
        Assert.That(data, Does.Contain(application).And.Not.Contain("Other"), panel.Status.Text);
        if (running) Assert.That(data, Does.Contain("PID 42").And.Contain("50.0%").And.Not.Contain("PID 41"));
        else Assert.That(data, Does.Contain(Strings.CliNoMatches));

        static ProcessUsage Studio(int pid, long started, double cpu) => new(pid, started, "rs.exe", cpu) { AppName = "Render Studio" };
    }

    [Test]
    public void AskAiDoesNotCallAnAppClosedWhileSamplingHasAGap()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        var gap = new MonitorSample(DateTimeOffset.UtcNow, null, [], 0, true);
        window.Session.Record(gap, gap);
        using var provider = new ScriptedProvider(AiProvider.OpenAi,
            Reads("""{"scope":"sample_performance","duration_seconds":10,"application":"Render Studio"}"""), Says("Done."));
        using var http = new HttpClient(provider);

        var pending = window.AskAi.AskAiAsync(OpenQuestion, new AiClient(http, http), _ => "key", requestClock: new DiagnosticClock());
        TestDispatcher.PumpUntil(() => pending.IsCompleted || panel.ReadingPreview.Visibility == Visibility.Visible);
        if (!pending.IsCompleted) Click(panel.ApproveReadings);
        TestDispatcher.Run(() => pending);

        Assert.That(string.Concat(provider.Payloads) + panel.Lines[^1].WinMonData, Does.Not.Contain(Strings.CliNoMatches));
    }

    [Test]
    public void AskAiReplaysEveryClaudeTurnAndStopsAfterThreeRounds()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = (window.Preferences with { Ai = ChartProvider(AiProvider.Claude) }).WithAiDataMode(AiDataMode.AutoApprove);
        using var provider = new ScriptedProvider(AiProvider.Claude,
            Reads("""{"scope":"history","window_minutes":60}"""), Reads(LiveRead), Reads(LiveRead), Says("Done."));
        using var http = new HttpClient(provider);
        var trends = new ResourceTrendArchive();
        trends.Add(new MonitorSample(DateTimeOffset.UtcNow.AddMinutes(-20), 91, [], 0) { IntervalSeconds = 1 });
        var pending = window.AskAi.AskAiAsync(OpenQuestion, new AiClient(http, http), _ => "key", ApprovalSample,
            readBackgroundTrends: _ => Task.FromResult(trends));
        TestDispatcher.PumpUntil(() => provider.Payloads.Count == 2 && panel.ReadingPreview.Visibility == Visibility.Visible);
        Assert.That(provider.Payloads, Has.Count.EqualTo(2), "A later model-selected read needs approval before transmission.");
        Click(panel.ApproveReadings);
        TestDispatcher.PumpUntil(() => provider.Payloads.Count == 3 && panel.ReadingPreview.Visibility == Visibility.Visible);
        Click(panel.ApproveReadings);
        TestDispatcher.Run(() => pending);

        Assert.That(panel.Lines[^1].Text, Is.EqualTo("Done."), panel.Status.Text);
        var sent = provider.Payloads.Select(payload => JsonSerializer.Deserialize<JsonElement>(payload)).ToArray();
        Assert.That(sent, Has.Length.EqualTo(4));
        for (var index = 1; index < sent.Length; index++)
        {
            foreach (var unchanged in new[] { "system", "tools" })
                Assert.That(sent[index].GetProperty(unchanged).GetRawText(), Is.EqualTo(sent[0].GetProperty(unchanged).GetRawText()));
            var earlier = sent[index - 1].GetProperty("messages").EnumerateArray().Select(message => message.GetRawText()).ToArray();
            var messages = sent[index].GetProperty("messages").EnumerateArray().ToArray();
            Assert.That(messages.Take(earlier.Length).Select(message => message.GetRawText()), Is.EqualTo(earlier));
            Assert.That(messages, Has.Length.EqualTo(earlier.Length + 2));
            var thinking = messages[^2].GetProperty("content")[0];
            Assert.That(thinking.GetProperty("thinking").GetString(), Is.EqualTo($"Step {index}"));
            Assert.That(thinking.GetProperty("signature").GetString(), Is.EqualTo($"sig{index}"));
        }
        Assert.That(sent[0].GetProperty("system")[0].GetProperty("cache_control").GetProperty("type").GetString(), Is.EqualTo("ephemeral"));
        Assert.That(provider.Payloads.Select(payload => payload.Split("cache_control").Length - 1), Is.All.EqualTo(1),
            "Only the fixed tools and system text are cached, never the question or the readings.");
        Assert.That(provider.Payloads[1], Does.Contain("[[chart:cpu-history]]"));
        Assert.That(sent.Select(body => body.TryGetProperty("tool_choice", out var choice) ? choice.GetProperty("type").GetString() : null),
            Is.EqualTo(new[] { null, null, null, "none" }));
    }

    [Test]
    public void AskAiAutoApproveRequiresReviewBeforeASecondModelSelectedRead()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        using var provider = new ScriptedProvider(AiProvider.OpenAi,
            Reads(LiveRead), Reads("""{"scope":"hardware_info"}"""), Says("Unreachable."));
        using var http = new HttpClient(provider);

        var pending = window.AskAi.AskAiAsync(OpenQuestion, new AiClient(http, http), _ => "key", ApprovalSample);
        TestDispatcher.PumpUntil(() => provider.Payloads.Count == 2 && panel.ReadingPreview.Visibility == Visibility.Visible);
        Assert.That(provider.Payloads, Has.Count.EqualTo(2));
        Click(panel.DeclineReadings);
        TestDispatcher.Run(() => pending);

        Assert.That(provider.Payloads, Has.Count.EqualTo(2), "Declining must prevent the new snapshot reaching the provider.");
        Assert.That(panel.ReadingPreview.Visibility, Is.Not.EqualTo(Visibility.Visible));
    }

    [Test]
    public void AskAiStopsReadingAtTheCallLimit()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        using var provider = new ScriptedProvider(AiProvider.OpenAi,
            Reads(LiveRead, LiveRead, LiveRead, LiveRead), Reads(LiveRead, LiveRead, LiveRead),
            Reads(LiveRead, LiveRead), Says("Done."));
        using var http = new HttpClient(provider);
        var reads = 0;
        var pending = window.AskAi.AskAiAsync(OpenQuestion, new AiClient(http, http), _ => "key", () =>
        {
            reads++;
            return ApprovalSample();
        });
        TestDispatcher.PumpUntil(() => provider.Payloads.Count == 2 && panel.ReadingPreview.Visibility == Visibility.Visible);
        Click(panel.ApproveReadings);
        TestDispatcher.PumpUntil(() => provider.Payloads.Count == 3 && panel.ReadingPreview.Visibility == Visibility.Visible);
        Click(panel.ApproveReadings);
        TestDispatcher.Run(() => pending);

        Assert.That(panel.Lines[^1].Text, Is.EqualTo("Done."), panel.Status.Text);
        Assert.That(reads, Is.EqualTo(AiDataTool.MaxQuestionCalls));
        Assert.That(provider.Payloads, Has.Count.EqualTo(4));
        Assert.That(provider.Payloads.Select(payload => payload.Contains("\"tools\"", StringComparison.Ordinal)),
            Is.EqualTo(new[] { true, true, true, false }));
        var last = JsonSerializer.Deserialize<JsonElement>(provider.Payloads[^1]).GetProperty("messages").EnumerateArray().Last();
        Assert.That(last.GetProperty("content").GetString(), Is.EqualTo(AiDataTool.LimitReached));
    }

    [Test]
    public void AskAiReadsFourAndAnswersExtraParallelCalls()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        using var provider = new ScriptedProvider(AiProvider.OpenAi,
            Reads(LiveRead, LiveRead, LiveRead, LiveRead, LiveRead, LiveRead), Says("Done."));
        using var http = new HttpClient(provider);
        var reads = 0;
        TestDispatcher.Run(() => window.AskAi.AskAiAsync(OpenQuestion, new AiClient(http, http), _ => "key", () =>
        {
            reads++;
            return ApprovalSample();
        }));

        Assert.That(panel.Lines[^1].Text, Is.EqualTo("Done."), panel.Status.Text);
        Assert.That(reads, Is.EqualTo(AiDataTool.MaxCalls));
        var results = JsonSerializer.Deserialize<JsonElement>(provider.Payloads[^1]).GetProperty("messages").EnumerateArray()
            .Where(message => message.GetProperty("role").GetString() == "tool")
            .Select(message => message.GetProperty("content").GetString()).ToArray();
        Assert.That(results, Has.Length.EqualTo(6));
        Assert.That(results[4..], Is.All.EqualTo(AiDataTool.RoundLimitReached));
    }

    [TestCase(false, TestName = "AskAiRoundTwo_DecliningSendsNothingFurther")]
    [TestCase(true, TestName = "AskAiRoundTwo_StopCancelsTheProviderRequest")]
    public void AskAiCanEndInTheSecondRound(bool stopWhileSending)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        using var provider = new ScriptedProvider(AiProvider.OpenAi,
            Reads(LiveRead), stopWhileSending ? null : Reads(LiveRead), Says("Unexpected."));
        using var http = new HttpClient(provider);
        var pending = window.AskAi.AskAiAsync(OpenQuestion, new AiClient(http, http), _ => "key", ApprovalSample);
        Click(panel.ApproveReadings);
        var expected = stopWhileSending ? Visibility.Collapsed : Visibility.Visible;
        TestDispatcher.PumpUntil(() => provider.Payloads.Count == 2 && panel.ReadingPreview.Visibility == expected);
        Assert.That(provider.Payloads, Has.Count.EqualTo(2));
        Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(expected));

        Click(stopWhileSending ? panel.Stop : panel.DeclineReadings);
        TestDispatcher.Run(() => pending);
        Assert.That(provider.Payloads, Has.Count.EqualTo(2));
        Assert.That(panel.Status.Text, Is.EqualTo(Strings.AiStopped));
        Assert.That(panel.Lines, Is.Empty);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AskAiKeepsCollectedReadingsWhenALaterRoundFails(bool rateLimited)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        // The second read asks for the last hour's traffic from background collection, which the diagnostic window skips.
        using var provider = new ScriptedProvider(AiProvider.OpenAi,
            Reads(LiveRead), Reads("""{"scope":"network_traffic","metric":"network_total"}"""), Says(""))
            { FinalStatus = rateLimited ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK };
        using var http = new HttpClient(provider);
        TestDispatcher.Run(() =>
            window.AskAi.AskAiAsync(OpenQuestion, new AiClient(http, http), _ => "key", ApprovalSample));

        Assert.That(provider.Payloads, Has.Count.EqualTo(3));
        var last = JsonSerializer.Deserialize<JsonElement>(provider.Payloads[^1]).GetProperty("messages").EnumerateArray().Last();
        Assert.That(last.GetProperty("content").GetString(), Is.EqualTo(Strings.AiBackgroundTrafficNone));
        var reply = panel.Lines[^1];
        Assert.That(reply.Text, Is.EqualTo(Strings.Format(Strings.AiReadingsWithoutAnalysis, Strings.AiDataUsed)));
        Assert.That(reply.WinMonData, Does.Contain("47.3%"));
        Assert.That(panel.Status.Text, Is.EqualTo(rateLimited ? Strings.AiLimit : ""));
    }

    [Test]
    public void AskAiFollowUpReadsTheTimeItFoundAndRejectsAFutureOne()
    {
        var now = new DateTimeOffset(2026, 12, 18, 15, 0, 0, TimeSpan.Zero);
        const string question = "What stands out yesterday?";
        Assert.That(Resolve("2026-12-17T14:32"), Is.EqualTo(new AiQuestionRange(HistoryTime: "2026-12-17T14:32")));
        Assert.That(Resolve("2026-12-18T15:01")?.HistoryTime, Is.Null);

        AiQuestionRange? Resolve(string time) => AiQuestionRange.ResolveModelRequest(
            new(AiDataSources.History, HistoryTime: time), question, now, TimeZoneInfo.Utc);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static ScriptedReply Reads(params string[] arguments) => new(null, arguments);
    private static ScriptedReply Says(string text) => new(text, []);

    private sealed record ScriptedReply(string? Text, string[] Arguments);

    /// <summary>Returns the replies in order. A null reply waits for cancellation.</summary>
    private sealed class ScriptedProvider(AiProvider provider, params ScriptedReply?[] replies) : HttpMessageHandler
    {
        internal List<string> Payloads { get; } = [];
        internal HttpStatusCode FinalStatus { get; init; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Payloads.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            var step = Payloads.Count;
            if (replies[step - 1] is not { } reply)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("The provider call should have been canceled.");
            }
            object[] chunks = provider == AiProvider.Claude
                ? [
                    new { type = "content_block_start", index = 0, content_block = new { type = "thinking", thinking = "", signature = "" } },
                    new { type = "content_block_delta", index = 0, delta = new { type = "thinking_delta", thinking = $"Step {step}" } },
                    new { type = "content_block_delta", index = 0, delta = new { type = "signature_delta", signature = $"sig{step}" } },
                    .. reply.Arguments.Select((arguments, index) => new { type = "content_block_start", index = index + 1,
                        content_block = new { type = "tool_use", id = $"call_{step}_{index}", name = "read_winmon_data",
                            input = JsonSerializer.Deserialize<JsonElement>(arguments) } }),
                    new { type = "content_block_delta", index = 9, delta = new { type = "text_delta", text = reply.Text ?? "" } }
                ]
                : [
                    new { choices = new[] { new { delta = new { content = reply.Text, tool_calls = reply.Arguments.Select((arguments, index) =>
                        new { index, id = $"call_{step}_{index}", function = new { name = "read_winmon_data", arguments } }) } } } },
                    new { choices = Array.Empty<object>(), usage = new { prompt_tokens = 10, completion_tokens = 2 } }
                ];
            var lines = chunks.Select(chunk => JsonSerializer.Serialize(chunk))
                .Append(provider == AiProvider.Claude ? """{"type":"message_stop"}""" : "[DONE]");
            return new(step == replies.Length ? FinalStatus : HttpStatusCode.OK)
                { Content = new StringContent(string.Join("\n\n", lines.Select(line => $"data: {line}")) + "\n\n") };
        }
    }
}
