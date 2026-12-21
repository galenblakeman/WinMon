using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [SetCulture("en-US")]
    public void AskAiReviewsLocallyWrittenIncidentReadingsBeforeTheNextCloudSend()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with { AutoCapture = window.Preferences.AutoCapture with { Folder = _directory } };
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        SaveAiIncident(_directory, "first", at, CaptureMetric.Cpu, 87, committed: 63);
        SaveAiIncident(_directory, "second", at.AddMinutes(1), CaptureMetric.Gpu, 54, committed: 76);
        using var handler = new UsageReplyHandler(answer: "Hello.");
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        TestDispatcher.Run(() => window.AskAi.AskAiAsync("Tell me a joke", client, _ => "key"));
        TestDispatcher.Run(() => window.AskAi.AskAiAsync("Compare the last two incidents", client, _ => "key"));
        Assert.That(panel.Lines[^1].Text, Does.Contain("87.0%"));
        Assert.That(handler.Payloads, Has.Count.EqualTo(1));

        var pending = window.AskAi.AskAiAsync("Tell me another joke", client, _ => "key");
        Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible), panel.Status.Text);
        Assert.That(panel.ReadingValues.Text, Does.Contain("87.0%"));
        Assert.That(handler.Payloads, Has.Count.EqualTo(1));
        panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TestDispatcher.Run(() => pending);
        Assert.That(handler.Payloads, Has.Count.EqualTo(2));

        TestDispatcher.Run(() => window.AskAi.AskAiAsync("And one more", client, _ => "key"));
        Assert.That(handler.Payloads, Has.Count.EqualTo(3), "Approved chat should not be reviewed again.");
    }

    [Test]
    public void AskAiSlowdownSurvivesADamagedBackgroundArchive()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        OpenApprovalPanel(window);
        window.Preferences = (window.Preferences with { Ai = ChartProvider(AiProvider.Ollama) }).WithAiDataMode(AiDataMode.AutoApprove);
        using var handler = new UsageReplyHandler(answer: "No readings cover that period.");
        using var http = new HttpClient(handler);
        var read = false;
        TestDispatcher.Run(() =>
            window.AskAi.AskAiAsync("Why was my PC slow in the last 3 hours?", new AiClient(http, http), _ => "key",
            readBackgroundTrends: _ =>
            {
                read = true;
                throw new InvalidDataException("Invalid resource trend archive.");
            }));
        Assert.That(read, Is.True);
    }

    [Test]
    public void AskAiSaysWhenAReplyWasCutOff()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        using var http = new HttpClient(new CutOffHandler());
        TestDispatcher.Run(() => window.AskAi.AskAiAsync("Tell me a joke", new AiClient(http, http), _ => "key"));
        Assert.That(panel.Lines[^1].Text, Is.EqualTo($"Partial\n\n{Strings.AiReplyCutOff}"));

        var cutOff = Conversation(ui)[^1];
        TestDispatcher.Run(() => window.AskAi.RetryAskAiAsync(reply: true, new AiClient(http, http), _ => "key"));
        Assert.That(Conversation(ui)[^1], Is.SameAs(cutOff), "Another cut-off answer is no better than the first.");
        Assert.That(panel.Status.Text, Is.EqualTo(Strings.AiRetryKeptReply));
        Assert.That(Retry(ui, AiProvider.OpenAi, reply: true, Says("The whole joke.")).Payloads, Has.Count.EqualTo(1));
        Assert.That(Conversation(ui)[^1].Content, Is.EqualTo("The whole joke."));
    }

    [Test]
    public void AskAiPanelKeepsTheReadersPlaceWhileAReplyStreams()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var panel = OpenApprovalPanel(ui.Window);
        var preferences = ui.Window.Preferences.Ai;
        var first = new AiMessage("user", "First");
        AiMessage[] chat = [first, new("assistant", string.Join("\n\n", Enumerable.Range(0, 200).Select(line => $"Line {line}")))];
        AiMessage[] turn = [.. chat, new("user", "Second")];
        Show(chat, "", busy: false);
        Assert.That(panel.Scroll.ScrollableHeight, Is.GreaterThan(100));
        Assert.That(AtEnd(), Is.True);

        panel.Scroll.ScrollToTop();
        panel.UpdateLayout();
        Show(turn, "", busy: true);
        Assert.That(AtEnd(), Is.True, "Sending a question should show it.");
        Show(turn, "Streaming\n\nreply", busy: true);
        Assert.That(AtEnd(), Is.True, "A reader at the end should follow the reply.");

        panel.Scroll.ScrollToTop();
        panel.UpdateLayout();
        Show(turn, "Streaming\n\nreply\n\ncontinues", busy: true);
        Assert.That(panel.Scroll.VerticalOffset, Is.Zero);
        Show([.. turn, new("assistant", "Streaming reply continues")], "", busy: false);
        Assert.That(panel.Scroll.VerticalOffset, Is.Zero);
        Show([first with { Content = "Another chat" }, chat[1]], "", busy: false);
        Assert.That(AtEnd(), Is.True, "Opening another chat should show its latest reply.");

        bool AtEnd() => panel.Scroll.VerticalOffset >= panel.Scroll.ScrollableHeight - 1;

        void Show(AiMessage[] messages, string pending, bool busy)
        {
            panel.Update(new AiPanelState(preferences, messages, pending, "", busy, AiDataMode.Review, null, null));
            panel.Measure(new Size(320, 480));
            panel.Arrange(new Rect(0, 0, 320, 480));
            panel.UpdateLayout();
        }
    }

    private sealed class CutOffHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    data: {"choices":[{"delta":{"content":"Partial"},"finish_reason":"length"}]}

                    data: [DONE]
                    """)
            });
    }
}
