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
    public void AskAiSlowdownPreviewsTheSameWindowForAllThreeSources()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        var center = DateTimeOffset.UtcNow.AddMinutes(-5);
        var app = new ProcessUsage(42, 17, "Meeting app", 0) { ImagePath = @"C:\private\meet.exe" };
        var inside = Sample(center, 92, new("router.internal", NetworkProbeOutcome.Timeout, null));
        var end = Sample(center.AddSeconds(15), 85, new("router.internal", NetworkProbeOutcome.Reply, 42));
        var late = Sample(center.AddSeconds(16), 100, new("other.internal", NetworkProbeOutcome.Reply, 1000));
        var early = Sample(center.AddSeconds(-31), 100, new("other.internal", NetworkProbeOutcome.Reply, 1000));
        var selection = new AiSpikeSelection(center, [early, inside, end, late], Traffic:
            [Traffic(early, 1, 0), Traffic(inside, 2, 1024), Traffic(Sample(center.AddSeconds(1), 80), 3, 3072),
                Traffic(late, 4, 8192)]);
        using var handler = new UsageReplyHandler(answer: "The readings show resource pressure and a missed probe.");
        using var http = new HttpClient(handler);

        var pending = window.AskAiAsync("Explain this spike", new AiClient(http, http), _ => "key", spike: selection);
        Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible), panel.Status.Text);
        Assert.That(handler.Payloads, Is.Empty);
        var preview = panel.ReadingValues.Text;
        Assert.That(preview, Does.Contain(Strings.Format(Strings.AiHistoryWindow,
                AiSkillData.Timestamp(center.AddSeconds(-30)), AiSkillData.Timestamp(end.Timestamp)))
            .And.Contain(Strings.Format(Strings.ConnectionsTrafficCoverage, 2))
            .And.Contain(Strings.Format(Strings.AiProbeSummary, 1, 1, 1, 0, "42.0", "42"))
            .And.Contain(Strings.Format(Strings.ConnectionsTrafficCoverage, 1))
            .And.Contain($"Meeting app · {Strings.ConnectionsReceived}: {UsageText.Bytes(2048)}")
            .And.Not.Contain("100.0 %").And.Not.Contain("router.internal").And.Not.Contain("other.internal")
            .And.Not.Contain("private"));
        panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FinishWindowCheck(pending);
        Assert.That(handler.Payloads.Single(), Does.Contain("Meeting app").And.Not.Contain("router.internal"));
        Assert.That(((AiChatLine[])panel.Transcript.ItemsSource)[^1].WinMonData, Is.EqualTo(preview));

        static MonitorSample Sample(DateTimeOffset at, double cpu, NetworkProbeReading? probe = null) =>
            new(at, cpu, [], 0) { IntervalSeconds = 1, Resources = new() { NetworkProbe = probe } };

        ConnectionCapture Traffic(MonitorSample sample, int stamp, long bytes) =>
            new(sample, null, [app], new ProcessNetworkFrame(stamp, 1, ProcessNetworkQuality.None,
                [new(app.ProcessId, app.CreationTicks, bytes, 0, null, null)]));
    }
}
