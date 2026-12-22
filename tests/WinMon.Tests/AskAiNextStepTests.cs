using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [SetCulture("en-US")]
    public void AskAiProcessNextStepRevealsTheExactProcessAcrossConflictingFilters()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove) with
        {
            AppsOnly = true, PinnedOnly = true, GroupProcesses = false
        };
        var spike = new MonitorSample(DateTimeOffset.UtcNow.AddMinutes(-20), 91, [new(42, 1, "Work_er.exe", 88)], 0) { IntervalSeconds = 1 };
        window.Session.History.Add(spike);
        using var provider = new ScriptedProvider(AiProvider.OpenAi,
            Reads("""{"scope":"history","window_minutes":60}"""), Says("Other.exe caused it. Stop it and raise the limit to 99%."));
        using var http = new HttpClient(provider);
        TestDispatcher.Run(() => window.AskAi.AskAiAsync(OpenQuestion, new AiClient(http, http), _ => "key",
            readBackgroundTrends: _ => Task.FromResult(new ResourceTrendArchive())));

        var buttons = NextStepButtons(panel);
        Assert.That(buttons.Select(button => ((AiNextStep)button.DataContext).Kind),
            Is.EqualTo(new[] { AiNextStepKind.History, AiNextStepKind.Process }));
        Assert.That(buttons.Select(AutomationProperties.GetName), Is.EqualTo(new[]
        {
            Strings.Format(Strings.AiNextStepHistory, spike.Timestamp.LocalDateTime.ToString(
                spike.Timestamp.LocalDateTime.Date == DateTime.Today ? "t" : "g")),
            Strings.Format(Strings.AiNextStepProcess, "Work_er.exe")
        }));
        Assert.That(buttons, Has.All.Matches<Button>(button => button.Focusable && button.IsTabStop && button.IsEnabled));

        Click(buttons[1]);
        Assert.That(window.SelectedSample, Is.SameAs(spike), "The process has ended, so Processes opens at the recorded time.");
        Assert.That(window.Processes.Selection.Contains(spike.Processes[0], grouped: false), Is.True);
        Assert.That((window.Processes.AppsOnlyCheckBox.IsChecked, window.Processes.PinnedOnlyCheckBox.IsChecked),
            Is.EqualTo((false, false)), "Only filters that can hide the exact historical process are relaxed in the view.");
        Assert.That((window.Preferences.AppsOnly, window.Preferences.PinnedOnly, window.Preferences.GroupProcesses),
            Is.EqualTo((true, true, false)), "The user's saved live-view preferences are not overwritten by a historical jump.");
        Assert.That(window.Processes.SearchText, Is.EqualTo("42"), "The PID distinguishes similar names and reused rankings.");
        Assert.That(provider.Payloads, Has.Count.EqualTo(2));

        window.SelectedSample = null;
        window.Session.ReplaceRestoredHistory([], 0);
        panel.RefreshNextSteps();
        Assert.That(Lines(panel)[^1].NextSteps!.Select(step => step.Kind), Is.EqualTo(new[] { AiNextStepKind.CaptureRule }),
            "The expired time and process are no longer offered.");
    }

    [TestCase("Show me Work_er.exe in Processes")]
    [TestCase("Show me work_er in the Processes tab")]
    [TestCase("Show me Chrome in Processes")]
    [TestCase("Why did CPU spike?")]
    [SetCulture("en-US")]
    public void AskAiFollowsTheMatchingNextStepWhenAskedToShowSomething(string question)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        var spike = new MonitorSample(DateTimeOffset.UtcNow.AddMinutes(-20), 91, [new(42, 1, "Work_er.exe", 88)], 0) { IntervalSeconds = 1 };
        window.Session.History.Add(spike);
        using var provider = new ScriptedProvider(AiProvider.OpenAi,
            Reads("""{"scope":"history","window_minutes":60}"""), Says("Work_er.exe peaked at 91%."));
        using var http = new HttpClient(provider);
        TestDispatcher.Run(() => window.AskAi.AskAiAsync(question, new AiClient(http, http), _ => "key",
            readBackgroundTrends: _ => Task.FromResult(new ResourceTrendArchive())));

        // History opens an owned window, which needs a shown main window, so only Processes is followed here.
        // The readings lead to Work_er.exe, so asking for Chrome keeps the button without jumping.
        Assert.That(window.ProcessesTab.IsChecked == true && window.SelectedSample == spike,
            Is.EqualTo(question.Contains("work_er", StringComparison.OrdinalIgnoreCase)));
    }

    [Test]
    [SetCulture("en-US")]
    public void AskAiPointsANamedAppLookupAtThatApp()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        var live = ApprovalSample() with { Processes = [new(7, 1, "Busy.exe", 90), new(42, 1, "Quiet.exe", 2)] };
        window.Session.Record(live, live);
        using var provider = new ScriptedProvider(AiProvider.OpenAi,
            Reads("""{"scope":"process_details","application":"Quiet"}"""), Says("Quiet.exe uses 2% CPU."));
        using var http = new HttpClient(provider);
        TestDispatcher.Run(() =>
            window.AskAi.AskAiAsync("Show me Quiet in Processes", new AiClient(http, http), _ => "key", () => live));

        Assert.That(Lines(panel)[^1].NextSteps!.First().Label, Is.EqualTo(Strings.Format(Strings.AiNextStepProcess, "Quiet.exe")));
        Assert.That(window.Processes.Selection.Contains(live.Processes[1], grouped: window.Preferences.GroupProcesses), Is.True,
            "The busier app does not take the jump.");
    }

    [TestCase("de-DE", "vmmem in Prozessen anzeigen", (int)AiNextStepKind.Process)]
    [TestCase("de-DE", "Was ist im Verlauf passiert?", null)]
    [TestCase("ja-JP", "プロセスでvmmemを表示", (int)AiNextStepKind.Process)]
    [TestCase("ja-JP", "履歴で 最大のスパイク を表示して", null)]
    [TestCase("ja-JP", "履歴で最大のスパイクを表示", (int)AiNextStepKind.History)]
    public void TranslatedNavigationRequestsUseTheButtonWording(string culture, string question, int? kind)
    {
        var previous = Thread.CurrentThread.CurrentUICulture;
        Thread.CurrentThread.CurrentUICulture = new System.Globalization.CultureInfo(culture);
        try
        {
            Assert.That((int?)AiNavigationRequest.Destination(question), Is.EqualTo(kind));
        }
        finally
        {
            Thread.CurrentThread.CurrentUICulture = previous;
        }
    }

    [TestCase("Show me vmmem in the Processes tab.", (int)AiNextStepKind.Process)]
    [TestCase("Could you please open the last spike in History?", (int)AiNextStepKind.History)]
    [TestCase("What happened before the spike in History?", null)]
    [TestCase("Show me CPU usage", null)]
    public void NavigationRequestsNameTheirTab(string question, int? kind) =>
        Assert.That((int?)AiNavigationRequest.Destination(question), Is.EqualTo(kind));

    [Test]
    public void AskAiNextStepOnlyPrefillsACaptureRule()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.AutoApprove);
        var rules = window.Preferences.AutoCapture;
        using var provider = new ScriptedProvider(AiProvider.OpenAi, Says("Worker leads."));
        using var http = new HttpClient(provider);
        TestDispatcher.Run(() =>
            window.AskAi.AskAiAsync("Show top processes by CPU.", new AiClient(http, http), _ => "key",
            () => ApprovalSample() with { Processes = [new(42, 1, "Worker.exe", 30)] }));

        Click(NextStepButtons(panel).Single());
        Assert.That(AiCaptureDraft.FromPrompt(panel.Prompt.Text, CaptureMetric.ApplicationCpu)?.Target, Is.EqualTo("Worker.exe"));
        Assert.That(provider.Payloads, Has.Count.EqualTo(1));
        Assert.That(window.Preferences.AutoCapture, Is.EqualTo(rules));

        var saved = AiSavedMessage.From(Conversation(ui)[^1]);
        Assert.That(saved.Restore().Lead, Is.EqualTo(new AiLead(null, CaptureMetric.ApplicationCpu, "Worker.exe")));
        Assert.That((saved with { Lead = new(null, (CaptureMetric)999, "Worker.exe") }).Restore().Lead, Is.Null);
    }

    private static Button[] NextStepButtons(AskAiPanel panel)
    {
        panel.Measure(new Size(420, 900));
        panel.Arrange(new Rect(0, 0, 420, 900));
        panel.UpdateLayout();
        return [.. Buttons(panel.Transcript).Where(button => button.DataContext is AiNextStep)];

        static IEnumerable<Button> Buttons(DependencyObject root)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                if (child is Button button) yield return button;
                foreach (var nested in Buttons(child)) yield return nested;
            }
        }
    }
}
