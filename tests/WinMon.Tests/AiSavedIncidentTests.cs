using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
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
    public void AskAiFindsSavedIncidentsByRecordedDateAndMetric()
    {
        var at = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        SaveAiIncident(_directory, "private-name", at, CaptureMetric.Cpu, 87);
        SaveAiIncident(_directory, "gpu", at.AddHours(1), CaptureMetric.Gpu, 54);
        SaveAiIncident(_directory, "next-day", at.AddDays(1), CaptureMetric.Cpu, 45);
        File.WriteAllText(Path.Combine(_directory, "broken.wmincident"), "private contents");

        const string prompt = "Find saved CPU incidents yesterday";
        var request = AiDataIntent.IdentifyRequests(prompt).Single();
        var query = AiQuestionRange.Resolve(request, prompt, at.AddDays(1), TimeZoneInfo.Utc)?.SavedIncidents;
        Assert.That(query, Is.Not.Null);
        var result = AiSavedIncidents.Read(_directory, query!, TimeZoneInfo.Utc, CancellationToken.None);
        Assert.That(result.HasData, Is.True);
        Assert.That(result.Text, Does.Contain("2026-12-18 12:00:00").And.Contain("87.0%")
            .And.Contain(Strings.Format(Strings.AiIncidentUnreadable, 1))
            .And.Not.Contain("54.0%").And.Not.Contain("45.0%").And.Not.Contain("private"));
    }

    [Test]
    [SetCulture("en-US")]
    public void AskAiComparesLatestMatchingSavedIncidentsOnlyAfterCloudApproval()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences with { AutoCapture = window.Preferences.AutoCapture with { Folder = _directory } };
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        var old = SaveAiIncident(_directory, "old-private", at.AddMinutes(-10), CaptureMetric.Cpu, 11);
        SaveAiIncident(_directory, "new-private", at.AddMinutes(10), CaptureMetric.Cpu, 91);
        SaveAiIncident(_directory, "middle-private", at, CaptureMetric.Cpu, 52);
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(1));
        SaveAiIncident(_directory, "gpu-private", at.AddMinutes(15), CaptureMetric.Gpu, 99);

        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        var visible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var descriptor = DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(Border));
        EventHandler observe = (_, _) =>
        {
            if (panel.ReadingPreview.Visibility == Visibility.Visible) visible.TrySetResult();
        };
        descriptor.AddValueChanged(panel.ReadingPreview, observe);
        try
        {
            var pending = window.AskAiAsync("Compare the last two saved CPU incidents", new AiClient(http, http), _ => "key");
            FinishWindowCheck(Task.WhenAny(visible.Task, pending));
            Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible), panel.Status.Text);
            Assert.That(handler.Payloads, Is.Empty);
            var preview = panel.ReadingValues.Text;
            Assert.That(preview, Does.Contain("52.0%").And.Contain("91.0%")
                .And.Contain(Strings.FlightRecorderDuring).And.Contain(Strings.Format(Strings.AiIncidentCoverage, 1, 1, 0))
                .And.Not.Contain("11.0%").And.Not.Contain("99.0%").And.Not.Contain("private"));
            Assert.That(preview.IndexOf("52.0%", StringComparison.Ordinal), Is.LessThan(preview.IndexOf("91.0%", StringComparison.Ordinal)));
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FinishWindowCheck(pending);
            Assert.That(handler.Payloads.Single(), Does.Contain("91.0%").And.Not.Contain("private"));
            Assert.That(((AiChatLine[])panel.Transcript.ItemsSource)[^1].WinMonData, Is.EqualTo(preview));
        }
        finally
        {
            descriptor.RemoveValueChanged(panel.ReadingPreview, observe);
        }
    }

    private static string SaveAiIncident(string folder, string name, DateTimeOffset at, CaptureMetric metric, double value)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".wmincident");
        var sample = new MonitorSample(at, value, [], 0) { Resources = new() { GpuPercent = value } };
        new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            [new(sample, null, [], null, null)], metric, 0)
        {
            Trigger = new IncidentTrigger(metric, 10, 1, value, "", null, null)
        }.Save(path);
        return path;
    }
}
