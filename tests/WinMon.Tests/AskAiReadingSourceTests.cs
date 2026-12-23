using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    /// <summary>Asks a local model one question and returns the prompt it received.</summary>
    private static string AskLocally(MainWindow window, string question,
        Func<CancellationToken, Task<ResourceTrendArchive>>? readBackgroundTrends = null)
    {
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        TestDispatcher.Run(() => window.AskAi.AskAiAsync(question, new AiClient(http, http), _ => null,
            readBackgroundTrends: readBackgroundTrends));
        using var request = JsonDocument.Parse(handler.Payloads[^1]);
        return request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!;
    }

    [TestCase("recorded")]
    [TestCase("empty")]
    [TestCase("unreadable")]
    [SetCulture("en-US")]
    public void AskAiReportsWhatEachRecorderCovers(string background)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var minute = RollingUsageArchive.CompletedMinuteEnd(DateTimeOffset.UtcNow).AddMinutes(-5);
        ui.Window.ResourceTrendsForFixture.Add(new MonitorSample(minute.AddSeconds(20), 10, [], 0) { IntervalSeconds = 4 });
        var archive = new ResourceTrendArchive();
        if (background == "recorded")
            archive.Add(new MonitorSample(minute.AddSeconds(30), 10, [], 0) { IntervalSeconds = 5 });

        var prompt = AskLocally(ui.Window, "Is background collection working?",
            _ => background == "unreadable" ? throw new IOException("fixture") : Task.FromResult(archive));

        Assert.That(prompt, Does.Contain(AiHistorySkill.FormatDurationCoverage(TimeSpan.FromHours(1), 3596)));
        Assert.That(prompt, Does.Contain(background switch
        {
            "recorded" => AiHistorySkill.FormatDurationCoverage(TimeSpan.FromHours(1), 3595),
            "empty" => $"{Strings.BackgroundCollectionTitle}\n{Strings.AiHistoryNoReadings}",
            _ => $"{Strings.BackgroundCollectionTitle}: {Strings.Unavailable}"
        }));
    }

    [TestCase("What capture rules do I have?")]
    [TestCase("What starts at sign-in?")]
    [TestCase("Which process is selected in the WinMon UI right now?")]
    [TestCase("Is fixture-app digitally signed?")]
    [TestCase("Which ports is fixture-app using?")]
    [SetCulture("en-US")]
    public void AskAiAnswersFromTheReadingTheQuestionNames(string question)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        window.StartupInventoryReaderForFixture = () => throw new Win32Exception(5);
        var app = new ProcessUsage(int.MaxValue - 3, 1, "fixture-app.exe", 1);
        var sample = new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), 18, [app], 0);
        window.Session.Record(sample, sample);

        var prompt = AskLocally(window, question);

        Assert.That(prompt, Does.Contain(question switch
        {
            "What capture rules do I have?" =>
                AiCaptureRules.Format(window.Preferences.AutoCapture, sample.Resources).Split('\n')[0],
            "What starts at sign-in?" => Strings.StartupInventoryPartial,
            "Which process is selected in the WinMon UI right now?" => "activeTab=processes",
            _ => "fixture-app"
        }));
    }

    [TestCase("recorded")]
    [TestCase("empty")]
    [TestCase("unreadable")]
    [SetCulture("en-US")]
    public void AskAiSlowdownFallsBackToBackgroundMinutes(string background)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var noon = DateTime.Today.AddDays(-1).AddHours(12);
        var archive = new ResourceTrendArchive();
        if (background == "recorded")
            archive.Add(new MonitorSample(new DateTimeOffset(noon.AddMinutes(4).AddSeconds(20)), 91, [], 0) { IntervalSeconds = 4 });

        var prompt = AskLocally(ui.Window, "Diagnose the slowdown from 12:00 to 12:10 yesterday",
            _ => background == "unreadable" ? throw new IOException("fixture") : Task.FromResult(archive));

        if (background == "recorded")
            Assert.That(prompt, Does.Contain(Strings.BackgroundCollectionTitle).And.Contain("91.0%"));
        else
            Assert.That(prompt, Does.Contain(Strings.AiHistoryNoReadings).And.Not.Contain(Strings.BackgroundCollectionTitle));
    }

    [TestCase("services", "service")]
    [TestCase("connections", "connection")]
    [TestCase("usage", "applicationGroup")]
    [TestCase("startup", "startupEntry")]
    public void DesktopContextFollowsTheActiveTab(string tab, string kind)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        (tab switch
        {
            "services" => window.ServicesTab,
            "connections" => window.ConnectionsTab,
            "usage" => window.UsageTab,
            _ => window.StartupAppsTab
        }).IsChecked = true;

        var context = AiDesktopContext.Capture(window);

        Assert.That((context.ActiveTab, context.SelectedKind), Is.EqualTo((tab, kind)));
        Assert.That(context.Format(), Does.Contain($"selection kind={kind} · value=none"));
    }
    [Test]
    public void AskAiSuggestionsUseTheLowestListeningPortOnlyWhenDataIsAllowed()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        var sample = ApprovalSample();
        NetworkConnection Row(int pid, int port, TcpState? state, TransportProtocol protocol = TransportProtocol.Tcp) =>
            new(pid, 1, protocol, new(IPAddress.Loopback, port), State: state);
        window.Session.Record(sample, sample, connections: new NetworkConnectionsFrame(
            [Row(41, 9000, TcpState.Listen), Row(42, 8009, TcpState.Listen), Row(43, 80, TcpState.Established),
                Row(0, 81, TcpState.Listen), Row(44, 82, null, TransportProtocol.Udp)],
            NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success));

        var allowed = panel.ReadSuggestionContext!();
        window.Preferences = window.Preferences.WithAiDataMode(AiDataMode.Off);
        var off = panel.ReadSuggestionContext!();

        Assert.That((allowed.ListenerPort, allowed.HasPortOwner, allowed.HasEarlierReadings), Is.EqualTo(((int?)8009, false, false)));
        Assert.That(off.ListenerPort, Is.Null);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ServicesTabReadsStartupTypesOnceAMinute(bool available)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var reads = 0;
        string[]? names = null;
        window.ServiceStartupReaderForFixture = (requested, _) =>
        {
            names = requested.ToArray();
            Interlocked.Increment(ref reads);
            return available
                ? new Dictionary<string, ServiceStartup> { ["Alpha"] = new(ServiceStartupMode.Manual, false) }
                : throw new Win32Exception(5);
        };
        var host = new ProcessUsage(123, 1, "svchost.exe", 1);
        var sample = new MonitorSample(DateTimeOffset.UtcNow, 18, [host], 0);
        window.Session.Record(sample, sample, new ServiceFrame(sample,
            [new("one", [new("Alpha", "Alpha service", 4, 123, 0)], host, [host])]));
        window.ServicesTab.IsChecked = true;
        window.RefreshVisiblePresentation();
        var reading = ui.Field("_serviceStartupReading");
        TestDispatcher.PumpUntil(() => reads > 0 && !(bool)reading.GetValue(window)!);
        window.RefreshVisiblePresentation();

        Assert.That(names, Is.EqualTo(new[] { "Alpha" }));
        Assert.That(reads, Is.EqualTo(1));
        TestDispatcher.PumpUntil(() => window.ServiceView.StartupForFixture("Alpha") ==
                                       (available ? Strings.ServiceStartupManual : null));
    }
}
