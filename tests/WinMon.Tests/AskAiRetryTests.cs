using System.Net;
using System.Net.Http;
using System.Windows;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void AskAiRetryReusesReadingsAndReplacesTheReplyOnlyWhenItSucceeds()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var panel = OpenApprovalPanel(ui.Window);
        LeaveReadingsWithoutAnalysis(ui);
        var collected = Conversation(ui)[^1];
        Assert.That(Lines(panel)[^1].CanRetry, Is.True);
        Assert.That(collected.ReadingsAt, Is.Not.Null);

        panel.Prompt.Text = "An unfinished draft";
        var empty = Retry(ui, AiProvider.OpenAi, reply: true, Says(""));
        Assert.That(empty.Payloads, Has.Count.EqualTo(1));
        Assert.That(Conversation(ui)[^1], Is.SameAs(collected));
        Assert.That(panel.Status.Text, Is.EqualTo(Strings.AiRetryKeptReply));

        // The provider already received these readings, so Review mode has nothing new to show.
        var provider = Retry(ui, AiProvider.OpenAi, reply: true, Says("CPU is moderate."));
        Assert.That(provider.Payloads[0], Does.Contain("47.3%").And.Contain($"{collected.ReadingsAt!.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss}")
            .And.Not.Contain("\"tools\""));
        Assert.That(Conversation(ui), Has.Length.EqualTo(2));
        var reply = Conversation(ui)[^1];
        Assert.That((reply.Content, reply.WinMonData, reply.ReadingsAt, reply.Incomplete),
            Is.EqualTo(("CPU is moderate.", collected.WinMonData, collected.ReadingsAt, false)));
        Assert.That(reply.Usage!.Value.Requests, Is.EqualTo(3), "The chat total still counts the replaced reply.");
        Assert.That(Lines(panel)[^1].CanRetry, Is.False);
        Assert.That(Lines(panel)[^1].ReadingsCollected, Is.Not.Null);
        Assert.That(panel.Prompt.Text, Is.EqualTo("An unfinished draft"));
    }

    [Test]
    public void AskAiRetryWithAnotherCloudProviderReviewsTheReadingsEvenInAutoMode()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        LeaveReadingsWithoutAnalysis(ui);
        var collected = Conversation(ui)[^1];
        window.Preferences = (window.Preferences with { Ai = ChartProvider(AiProvider.Claude) }).WithAiDataMode(AiDataMode.AutoApprove);
        Assert.That(Lines(panel)[^1].CanRetry, Is.True);

        using var provider = new ScriptedProvider(AiProvider.Claude, Says("Moderate."));
        using var http = new HttpClient(provider);
        foreach (var approve in new[] { false, true })
        {
            var pending = window.AskAi.RetryAskAiAsync(reply: true, new AiClient(http, http), _ => "key");
            Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible), panel.Status.Text);
            Assert.That(panel.ReadingValues.Text, Does.Contain("47.3%"));
            Click(approve ? panel.ApproveReadings : panel.DeclineReadings);
            TestDispatcher.Run(() => pending);
            Assert.That(provider.Payloads, Has.Count.EqualTo(approve ? 1 : 0));
            if (!approve) Assert.That(Conversation(ui)[^1], Is.SameAs(collected));
        }
        Assert.That(Conversation(ui)[^1].SnapshotApproval, Is.EqualTo(AiProvider.Claude));
    }

    [Test]
    public void AskAiRetriesAFailedQuestionWithItsReadingsAfterAProviderSwitch()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        using var failing = new ScriptedProvider(AiProvider.OpenAi, Says("")) { FinalStatus = HttpStatusCode.TooManyRequests };
        using var http = new HttpClient(failing);
        TestDispatcher.Run(() =>
            window.AskAi.AskAiAsync("Which processes are using the most CPU right now?", new AiClient(http, http), _ => "key", ApprovalSample));
        Assert.That(Conversation(ui), Is.Empty);
        Assert.That(panel.RetryQuestion.Visibility, Is.EqualTo(Visibility.Visible), panel.Status.Text);

        window.Preferences = (window.Preferences with { Ai = ChartProvider(AiProvider.Ollama) }).WithAiDataMode(AiDataMode.Off);
        Assert.That(panel.RetryQuestion.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(Retry(ui, AiProvider.Ollama, reply: false, Says("Unexpected.")).Payloads, Is.Empty);
        Assert.That(panel.Status.Text, Is.EqualTo(Strings.AiRetryNeedsData));

        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.Review);
        var provider = Retry(ui, AiProvider.Ollama, reply: false, Says("Worker leads."));
        Assert.That(provider.Payloads.Single(), Does.Contain("47.3%"));
        Assert.That(Conversation(ui)[^1].Content, Is.EqualTo("Worker leads."));
        Assert.That(panel.RetryQuestion.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(AiSavedMessage.From(Conversation(ui)[^1]).Restore().ReadingsAt, Is.EqualTo(Conversation(ui)[^1].ReadingsAt));
    }

    private static void LeaveReadingsWithoutAnalysis(UpdateUi ui)
    {
        var panel = (AskAiPanel)ui.Window.AskAiContent.Content;
        using var provider = new ScriptedProvider(AiProvider.OpenAi, Reads(LiveRead), Says(""));
        using var http = new HttpClient(provider);
        var pending = ui.Window.AskAi.AskAiAsync(OpenQuestion, new AiClient(http, http), _ => "key", ApprovalSample);
        Click(panel.ApproveReadings);
        TestDispatcher.Run(() => pending);
        Assert.That(Conversation(ui)[^1].WinMonData, Does.Contain("47.3%"), panel.Status.Text);
    }

    private static ScriptedProvider Retry(UpdateUi ui, AiProvider name, bool reply, params ScriptedReply?[] replies)
    {
        var provider = new ScriptedProvider(name, replies);
        using var http = new HttpClient(provider);
        TestDispatcher.Run(() => ui.Window.AskAi.RetryAskAiAsync(reply, new AiClient(http, http), _ => "key"));
        return provider;
    }

    private static AiMessage[] Conversation(UpdateUi ui) => ui.Window.AskAi.ConversationForFixture;
    private static AiChatLine[] Lines(AskAiPanel panel) => panel.Lines;
}
