using System.IO;
using System.Net.Http;
using System.Reflection;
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
    public void AskAiRecordingRequiresApprovalAndSavesOnlyTheRequestedWindow()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove) with
        {
            AutoCapture = window.Preferences.AutoCapture with { Folder = _directory }
        };
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var clock = new DiagnosticClock();
        var prior = DateTimeOffset.UtcNow.AddSeconds(-5);
        var catalog = AiPromptSuggestions.Catalog().Single(group => group.Label == Strings.AiSuggestionsAll).Children!;
        var (prompt, _, _) = catalog.Single(item => item.Label == Strings.AiSuggestionRecord).CreatePrompt(prior.LocalDateTime);
        var pending = window.AskAiAsync(prompt, new AiClient(http, http),
            UnexpectedProviderKey, requestClock: clock);
        AddRecordingSample(window.Session, prior, 99);
        clock.Advance(TimeSpan.FromMinutes(3));
        Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(panel.ApproveReadings.Content, Is.EqualTo(Strings.AiRecordingStart));
        Assert.That(panel.ReadingValues.Text, Does.Contain("60 seconds"));
        Assert.That(pending.IsCompleted, Is.False);
        Assert.That(FlightRecorderWindow.ListSavedIncidents(_directory, default), Is.Empty);

        panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FinishWindowCheck(clock.WaitForDelayAsync(TimeSpan.FromSeconds(60), timeout.Token, 1));
        AddRecordingSample(window.Session, prior.AddSeconds(1), 98); // Delivered late from before approval.
        var afterApproval = DateTimeOffset.UtcNow;
        clock.Advance(TimeSpan.FromSeconds(1));
        AddRecordingSample(window.Session, afterApproval.AddSeconds(1), 40);
        clock.Advance(TimeSpan.FromSeconds(58));
        AddRecordingSample(window.Session, afterApproval.AddSeconds(58), 85);
        Assert.That(FlightRecorderWindow.ListSavedIncidents(_directory, default), Is.Empty);
        clock.Advance(TimeSpan.FromSeconds(1));
        AddRecordingSample(window.Session, afterApproval.AddSeconds(59), 100); // Arrived after the deadline.
        FinishWindowCheck(pending);

        var file = FlightRecorderWindow.ListSavedIncidents(_directory, default).Single();
        var incident = IncidentRecording.Load(file.Path);
        Assert.That(incident.Observations.Select(row => row.Sample.TotalCpuPercent), Is.EqualTo(new[] { 40, 85 }));
        Assert.That(incident.SelectedIndex, Is.EqualTo(1));
        Assert.That(incident.Trigger, Is.Null);
        var search = AiSavedIncidents.Read(_directory, new(5, false, "", null), TimeZoneInfo.Utc, default);
        var id = AiSavedIncidents.IdFor(file);
        Assert.That(search.Text, Does.Contain($"#{id}"));
        var reply = ((AiChatLine[])panel.Transcript.ItemsSource)[^1];
        Assert.That(reply.Text, Does.Contain($"#{id}"));
        Assert.That(reply.RecordedIncidentId, Is.EqualTo(id));
        Assert.That(handler.Payloads, Is.Empty);
    }

    [Test]
    [SetCulture("en-US")]
    public void AskAiRecordingActionReopensAndUsesTheIncidentApproval()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.Review) with
        {
            AutoCapture = window.Preferences.AutoCapture with { Folder = _directory }
        };
        var path = SaveAiIncident(_directory, "private-recording", DateTimeOffset.UtcNow.AddMinutes(-2), CaptureMetric.Cpu, 87);
        var id = AiSavedIncidents.IdFor(new(path, File.GetLastWriteTimeUtc(path)));
        var history = (AiChatHistory)ui.Field("_aiHistory").GetValue(window)!;
        var saved = new AiSavedChat(Guid.NewGuid(), DateTimeOffset.UtcNow, AiProvider.OpenAi,
        [
            AiSavedMessage.From(new("user", "Record the next 60 seconds")),
            AiSavedMessage.From(new("assistant", "Recording complete") { RecordedIncidentId = id, UsesWinMonContext = true })
        ]);
        FinishWindowCheck(history.SaveAsync(saved));
        var read = history.ReadAsync();
        FinishWindowCheck(read);
        var reopened = read.Result.Single();
        Assert.That(reopened.Messages[^1].Restore().RecordedIncidentId, Is.EqualTo(id));
        typeof(MainWindow).GetMethod("SelectAskAiChat", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [reopened]);
        panel.Measure(new Size(420, 660));
        panel.Arrange(new Rect(0, 0, 420, 660));
        panel.UpdateLayout();
        var container = (ContentPresenter)panel.Transcript.ItemContainerGenerator.ContainerFromIndex(1);
        var analyze = (Button)panel.Transcript.ItemTemplate.FindName("AnalyzeIncident", container);
        Assert.That(analyze.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(analyze.IsEnabled, Is.True);
        analyze.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FinishWindowCheck(WaitForAsync(() => panel.ReadingPreview.Visibility == Visibility.Visible));
        Assert.That(panel.ReadingValues.Text, Does.Contain($"#{id}").And.Contain("87.0%").And.Not.Contain("private-recording"));
        panel.DeclineReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FinishWindowCheck(WaitForAsync(() => panel.ReadingPreview.Visibility != Visibility.Visible));

        static async Task WaitForAsync(Func<bool> condition)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!condition()) await Task.Delay(10, timeout.Token);
        }
    }

    [TestCase("decline")]
    [TestCase("stop")]
    [TestCase("empty")]
    [TestCase("range")]
    [TestCase("off")]
    [SetCulture("en-US")]
    public void AskAiRecordingDoesNotSaveCanceledOrEmptyAttempts(string outcome)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with { AutoCapture = window.Preferences.AutoCapture with { Folder = _directory } };
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var clock = new DiagnosticClock();
        if (outcome == "off") window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.Off);
        var prompt = outcome == "range" ? "Record the next 301 seconds" : "Could you record for one minute?";
        var pending = window.AskAiAsync(prompt, new AiClient(http, http),
            UnexpectedProviderKey, requestClock: clock);
        if (outcome is "off" or "range")
            Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Collapsed));
        else if (outcome == "decline")
            panel.DeclineReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else
        {
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FinishWindowCheck(clock.WaitForDelayAsync(TimeSpan.FromSeconds(60), timeout.Token, 1));
            if (outcome == "stop")
            {
                AddRecordingSample(window.Session, DateTimeOffset.UtcNow, 90);
                panel.Stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else
                clock.Advance(TimeSpan.FromSeconds(60));
        }

        FinishWindowCheck(pending);
        Assert.That(panel.Status.Text, Is.EqualTo(outcome switch
        {
            "empty" => Strings.AiRecordingNoReadings,
            "range" => Strings.Format(Strings.AiRecordingRange, 300),
            "off" => Strings.AiRecordingNeedsData,
            _ => Strings.AiStopped
        }));
        Assert.That(FlightRecorderWindow.ListSavedIncidents(_directory, default), Is.Empty);
        Assert.That(handler.Payloads, Is.Empty);
    }

    private static void AddRecordingSample(MonitorSession session, DateTimeOffset time, double cpu)
    {
        var sample = new MonitorSample(time, cpu, [], 0);
        session.Record(sample, sample);
        // A fixture writes the same history and raises the same post-record event as a live drain.
        var recorded = typeof(MonitorSession).GetField(nameof(MonitorSession.LiveSampleRecorded),
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((Action<MonitorSample>?)recorded.GetValue(session))?.Invoke(sample);
    }
}
