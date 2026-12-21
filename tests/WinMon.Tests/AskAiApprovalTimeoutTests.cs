using System.ComponentModel;
using System.Net;
using System.Net.Http;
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
    [Test]
    public void AskAiLocalDiskAnswerPreservesTheCloudProviderReview()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        TestDispatcher.Run(() =>
            window.AskAi.AskAiAsync("Tell me a story about a private project.", client, _ => "fixture-key"));
        Assert.That(handler.Payloads, Has.Count.EqualTo(1));

        window.Preferences = window.Preferences with { Ai = window.Preferences.Ai with { Provider = AiProvider.Claude } };
        panel.DataModeAuto.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        TestDispatcher.Run(() => window.AskAi.AskAiAsync("Show disk capacity", client, UnexpectedProviderKey,
            readDiskCapacity: _ => [new("R:", 100L << 30, 3L << 30)]));

        var pending = window.AskAi.AskAiAsync("Continue the story.", client, _ => "fixture-key");
        Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(panel.ApproveReadings.Content, Is.EqualTo(Strings.AiSendChat));
        Assert.That(panel.ReadingValues.Text, Does.Contain("private project").And.Contain("R:"));
        Assert.That(handler.Payloads, Has.Count.EqualTo(1));
        panel.DeclineReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TestDispatcher.Run(() => pending);
        Assert.That(handler.Payloads, Has.Count.EqualTo(1));
    }

    [Test]
    public void AskAiAutoApproveSendsDetailedReadingsAndKeepsTheModeForEachProvider()
    {
        using var ui = new UpdateUi(_directory);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        const string process = "PrivateProcessFixture";
        const string question = "Show top processes by CPU.";

        var pending = Ask();
        Assert.That(panel.DataModeReview.IsChecked, Is.True);
        Assert.That(panel.ReadingValues.Text, Does.Contain(process));
        Assert.That(handler.Payloads, Is.Empty);
        panel.DataModeAuto.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        TestDispatcher.Run(() => pending);
        Assert.That(panel.DataModeAuto.IsChecked, Is.True);
        Assert.That(handler.Payloads.Single(), Does.Contain(process));
        var transcript = panel.Lines;
        Assert.That(transcript[^1].AutoApproval, Is.EqualTo(Strings.Format(Strings.AiAutoSendEvidence, "OpenAI")));

        panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TestDispatcher.Run(() => Ask());
        Assert.That(handler.Payloads, Has.Count.EqualTo(2));
        Assert.That(handler.Payloads[^1], Does.Contain(process));

        var openAi = window.Preferences.Ai;
        window.Preferences = window.Preferences with { Ai = openAi with { Provider = AiProvider.Claude } };
        Assert.That(panel.DataModeReview.IsChecked, Is.True);
        panel.DataModeAuto.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var transfer = Ask();
        Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(panel.ApproveReadings.Content, Is.EqualTo(Strings.AiSendChat));
        Assert.That(handler.Payloads, Has.Count.EqualTo(2));
        panel.DeclineReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TestDispatcher.Run(() => transfer);
        panel.DataModeOff.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        window.Preferences = window.Preferences with { Ai = openAi };
        Assert.That(panel.DataModeAuto.IsChecked, Is.True);
        window.Preferences = window.Preferences with { Ai = openAi with { Provider = AiProvider.Claude } };
        Assert.That(panel.DataModeOff.IsChecked, Is.True);
        window.Preferences = window.Preferences with { Ai = openAi };

        TestDispatcher.Run(() => window._settingsWriteTask);
        var read = window.Store.LoadAsync();
        TestDispatcher.Run(() => read);
        var saved = read.GetAwaiter().GetResult();
        Assert.That(saved.AiDataSharing?.For(AiProvider.OpenAi), Is.EqualTo(AiDataMode.AutoApprove));
        Assert.That(saved.AiDataSharing?.For(AiProvider.Claude), Is.EqualTo(AiDataMode.Off));

        panel.DataModeReview.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var reviewed = Ask();
        Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(handler.Payloads, Has.Count.EqualTo(2));
        panel.DataModeOff.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        TestDispatcher.Run(() => reviewed);
        Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Collapsed));

        TestDispatcher.Run(() => Ask());
        Assert.That(handler.Payloads[^1], Does.Not.Contain(process).And.Not.Contain("read_winmon_data"));
        TestDispatcher.Run(() => window._settingsWriteTask);

        Task Ask() => window.AskAi.AskAiAsync(question, client, _ => "fixture-key", () =>
            new MonitorSample(DateTimeOffset.UtcNow.AddSeconds(-1), 47.3,
                [new ProcessUsage(13, 1, process, 20)], 0) { IntervalSeconds = 1 });
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AskAiUnusableReplyKeepsApprovedReadingsOrLeavesTheQuestionReadyToRetry(bool allowData)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(allowData ? AiDataMode.Review : AiDataMode.Off);
        using var handler = new UsageReplyHandler(unusable: true);
        using var http = new HttpClient(handler);
        const string question = "How busy is my PC right now?";
        panel.Prompt.Text = question;

        var pending = window.AskAi.AskAiAsync(question, new AiClient(http, http), _ => "fixture-key",
            () => allowData ? ApprovalSample() : throw new InvalidOperationException("WinMon data was disabled."));
        if (allowData)
        {
            Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(handler.Payloads, Is.Empty);
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        TestDispatcher.Run(() => pending);

        Assert.That(handler.Payloads, Has.Count.EqualTo(1));
        var transcript = panel.Lines;
        if (allowData)
        {
            Assert.That(transcript, Has.Length.EqualTo(2));
            Assert.That(transcript[^1].Text, Is.EqualTo(Strings.Format(Strings.AiReadingsWithoutAnalysis, Strings.AiDataUsed)));
            Assert.That(transcript[^1].WinMonData, Does.Contain("47.3%"));
        }
        else
        {
            Assert.That(transcript, Is.Empty);
            Assert.That(panel.Status.Text, Is.EqualTo(Strings.Format(Strings.AiQuestionReplyProblem, Strings.AskAi)));
            Assert.That(panel.Prompt.Text, Is.EqualTo(question));
            Assert.That(panel.Ask.IsEnabled, Is.True);
        }
    }

    [Test]
    public void AskAiCloudApprovalOutlastsTheOriginalDeadlineAndRestartsTheProviderTimeout()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var panel = OpenApprovalPanel(ui.Window);
        var clock = new DiagnosticClock();
        using var handler = new ApprovalTestHandler(requestSnapshot: true);
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var client = new AiClient(http, http);
        const string question = "Can you assess the workload on this machine?";
        var reviewOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var visibility = DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(Border));
        EventHandler observe = (_, _) =>
        {
            if (panel.ReadingPreview.Visibility == Visibility.Visible) reviewOpened.TrySetResult();
        };
        visibility.AddValueChanged(panel.ReadingPreview, observe);
        try
        {
            panel.Prompt.Text = question;
            var pending = ui.Window.AskAi.AskAiAsync(question, client, _ => "fixture-key", ApprovalSample, requestClock: clock);
            TestDispatcher.Run(() => handler.ToolStarted.Task);
            clock.Advance(TimeSpan.FromSeconds(119));
            handler.ReturnToolCall.TrySetResult();
            TestDispatcher.Run(() => reviewOpened.Task);

            clock.Advance(TimeSpan.FromMinutes(5));
            TestDispatcher.Run(() => ui.Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task);
            Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(handler.Calls, Is.EqualTo(1));
            Assert.That(pending.IsCompleted, Is.False);

            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestDispatcher.Run(() => handler.ContinuationStarted.Task);
            var providerToken = handler.ContinuationStarted.Task.GetAwaiter().GetResult();
            Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(handler.Calls, Is.EqualTo(2));

            clock.Advance(TimeSpan.FromSeconds(119));
            Assert.That(providerToken.IsCancellationRequested, Is.False);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.That(providerToken.IsCancellationRequested, Is.True);
            TestDispatcher.Run(() => pending);
            Assert.That(panel.Status.Text, Is.EqualTo(Strings.AiConnectionProblem));
            Assert.That(panel.Lines[^1].WinMonData, Does.Contain("47.3%"));
        }
        finally
        {
            visibility.RemoveValueChanged(panel.ReadingPreview, observe);
        }
    }

    [TestCase("stop", TestName = "AskAiCloudReview_StopCancelsWithoutSending")]
    [TestCase("decline", TestName = "AskAiCloudReview_DecliningCancelsWithoutSending")]
    [TestCase("close", TestName = "AskAiCloudReview_ClosingCancelsWithoutSending")]
    [TestCase("revoke", TestName = "AskAiCloudReview_RevokingDataCancelsWithoutSending")]
    public void AskAiCloudApprovalRemainsCancellableWhileTheDeadlineIsPaused(string action)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var panel = OpenApprovalPanel(ui.Window);
        var clock = new DiagnosticClock();
        using var handler = new ApprovalTestHandler(requestSnapshot: false);
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        const string question = "How busy is my PC right now?";
        panel.Prompt.Text = question;
        var pending = ui.Window.AskAi.AskAiAsync(question, new AiClient(http, http), _ => "fixture-key",
            ApprovalSample, requestClock: clock);
        clock.Advance(TimeSpan.FromMinutes(5));
        TestDispatcher.Run(() => ui.Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task);
        Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible));

        Button control;
        switch (action)
        {
            case "stop": control = panel.Stop; break;
            case "decline": control = panel.DeclineReadings; break;
            case "close": control = panel.CloseChat; break;
            default:
                panel.DataModeOff.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                TestDispatcher.Run(() => pending);
                AssertCanceled();
                return;
        }
        control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TestDispatcher.Run(() => pending);
        AssertCanceled();

        void AssertCanceled()
        {
            Assert.That(handler.Calls, Is.Zero);
            Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(panel.Status.Text, Is.EqualTo(Strings.AiStopped));
            Assert.That(panel.Prompt.Text, Is.EqualTo(question));
        }
    }

    private static AskAiPanel OpenApprovalPanel(MainWindow window)
    {
        var resources = Application.Current.Resources;
        if (!resources.Contains("PinnedOnlySwitch")) resources["PinnedOnlySwitch"] = new Style(typeof(CheckBox));
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.OpenAi, CloudModel = "fixture", CredentialId = Guid.NewGuid() }
        };
        window.AskAiButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return (AskAiPanel)window.AskAiContent.Content;
    }

    private static MonitorSample ApprovalSample() =>
        new(DateTimeOffset.UtcNow.AddSeconds(-1), 47.3, [], 0) { IntervalSeconds = 1 };

    private sealed class ApprovalTestHandler(bool requestSnapshot) : HttpMessageHandler
    {
        private int _calls;
        internal int Calls => Volatile.Read(ref _calls);
        internal TaskCompletionSource ToolStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReturnToolCall { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<CancellationToken> ContinuationStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) == 1 && requestSnapshot)
            {
                ToolStarted.TrySetResult();
                await ReturnToolCall.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """
                        data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"approval","function":{"name":"read_winmon_data","arguments":"{\"scope\":\"live_performance\"}"}}]}}]}

                        data: [DONE]

                        """)
                };
            }

            ContinuationStarted.TrySetResult(cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("The provider call should have been canceled.");
        }
    }
}
