using System.Net;
using System.Net.NetworkInformation;
using System.Net.Http;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiPortLookupTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    [TestCase("What process is using port 47993", 47993, null, false)]
    [TestCase("Which process is listening on local TCP port 47993?", 47993, TransportProtocol.Tcp, true)]
    [TestCase("Who owns UDP port 53?", 53, TransportProtocol.Udp, false)]
    public void ParsesLocalPortAndProtocol(string question, int port, TransportProtocol? protocol, bool listenersOnly) =>
        Assert.That(AiPortLookup.Parse(question), Is.EqualTo(new AiPortLookup(port, protocol, listenersOnly)));

    [TestCase("What process is using remote port 47993")]
    [TestCase("What process is using port 65536")]
    [TestCase("What process is using port 0")]
    [TestCase("proceed")]
    public void LeavesUnrelatedOrInvalidRequestsUnmatched(string question) =>
        Assert.That(AiPortLookup.Parse(question), Is.Null);

    [Test]
    public void TcpListenerQuestionExcludesEstablishedConnectionsOnTheSamePort()
    {
        var frame = new NetworkConnectionsFrame(
        [
            new(42, 1, TransportProtocol.Tcp, new(IPAddress.Loopback, 47993), null, TcpState.Listen),
            new(43, 1, TransportProtocol.Tcp, new(IPAddress.Loopback, 47993), new(IPAddress.Loopback, 50001), TcpState.Established)
        ], NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success);
        var capture = new ConnectionCapture(new MonitorSample(Now, 10, [], 0), frame,
            [new ProcessUsage(42, 1, "Listener", 0), new ProcessUsage(43, 1, "Connected", 0)], null);
        var listener = AiPortLookup.Parse("Who listens on TCP port 47993?")!.Value;
        Assert.That(listener.Read(capture, Now)?.Text, Does.Contain("Listener").And.Not.Contain("Connected"));
        var establishedOnly = capture with { Connections = frame with { Connections = [frame.Connections[1]] } };
        Assert.That(listener.Read(establishedOnly, Now)?.Text, Does.Contain(Strings.ConnectionsEmpty).And.Not.Contain("Connected"));
        Assert.That(new AiPortLookup(47993, TransportProtocol.Tcp).Read(establishedOnly, Now)?.Text, Does.Contain("Connected"));
    }

    [Test]
    public void ReadsLocalOwnersByLifetimeWithoutExposingAddressesOrPaths()
    {
        var sample = new MonitorSample(Now.AddSeconds(-1), 31, [], 0);
        var frame = new NetworkConnectionsFrame(
        [
            new(42, 1, TransportProtocol.Tcp, new(IPAddress.Loopback, 47993), null, TcpState.Listen),
            new(42, 1, TransportProtocol.Tcp, new(IPAddress.IPv6Loopback, 47993), null, TcpState.Listen),
            new(43, 1, TransportProtocol.Tcp, new(IPAddress.Loopback, 47993), null, TcpState.Listen),
            new(44, 1, TransportProtocol.Udp, new(IPAddress.Loopback, 47993)),
            new(45, 1, TransportProtocol.Tcp, new(IPAddress.Loopback, 50001), new(IPAddress.Loopback, 47993))
        ], NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success);
        var capture = new ConnectionCapture(sample, frame,
            [new ProcessUsage(42, 1, "KnownOwner", 0) { ImagePath = @"C:\private\KnownOwner.exe" },
             new ProcessUsage(43, 2, "ReusedPid", 0)], null);
        var result = new AiPortLookup(47993, TransportProtocol.Tcp).Read(capture, Now);
        var snapshot = result?.Text;
        Assert.That(snapshot, Does.Contain("KnownOwner · PID 42 · TCP · Listening")
            .And.Contain("Unknown process · PID 43")
            .And.Not.Contain("ReusedPid").And.Not.Contain("PID 44").And.Not.Contain("PID 45")
            .And.Not.Contain("127.0.0.1").And.Not.Contain(@"C:\private"));
        Assert.That(snapshot!.Split('\n').Count(line => line.Contains("KnownOwner", StringComparison.Ordinal)), Is.EqualTo(1));
        Assert.That(result!.Owner, Is.Null);
        Assert.That(new AiPortLookup(47993, null).Read(capture, Now.AddSeconds(4)), Is.Null);
    }

    [Test]
    public void OwnerReadoutReportsTheDisplayLimitAndKeepsAnAmbiguousReference()
    {
        var owners = Enumerable.Range(1, 13).Select(pid => new ProcessUsage(pid, 1, $"Owner {pid}", 0)).ToArray();
        var endpoints = owners.Select(owner => new NetworkConnection(
            owner.ProcessId, 1, TransportProtocol.Udp, new(IPAddress.Loopback, 47993))).ToArray();
        var frame = new NetworkConnectionsFrame(
            endpoints, NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success);
        var capture = new ConnectionCapture(new MonitorSample(Now, 10, [], 0), frame, owners, null);

        var result = new AiPortLookup(47993, null).Read(capture, Now);

        Assert.That(result?.Text, Does.Contain("Owner 12 ·").And.Not.Contain("Owner 13 ·")
            .And.Contain(Strings.Format(Strings.AiLocalPortOwnerLimit, 12, 13)));
        Assert.That(result?.Owner, Is.Null);
    }

    [TestCase(null, 101L, true)]
    [TestCase(null, 102L, false)]
    [TestCase(100L, 101L, false)]
    public void RefreshMatchesAnOwnerOnlyWhenTheLifetimeBracketsTheEndpointRead(
        long? endpointCreation, long creationAfter, bool expectName)
    {
        var frame = new NetworkConnectionsFrame(
            [new(14556, endpointCreation, TransportProtocol.Tcp, new(IPAddress.Loopback, 47993), null, TcpState.Established)],
            NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success);
        var original = new ConnectionCapture(new MonitorSample(Now, 10, [], 0), frame, [], null);
        var lookup = new AiPortLookup(47993, null);
        Assert.That(lookup.NeedsOwnerRefresh(original, Now), Is.True);

        var refreshed = lookup.LinkRefreshedOwners(frame,
            [new(14556, 101, "FixtureService", 0)], [new(14556, creationAfter, "FixtureService", 0)], Now);
        var answer = lookup.Read(refreshed, Now);
        Assert.That(answer?.Text, Does.Contain(expectName ? "FixtureService · PID 14556" : "Unknown process · PID 14556"));
    }
}

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void AskAiPortLookupAnswersLocallyEvenWithACloudProvider(bool resume)
    {
        const string question = "What process is using port 47993";
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        if (resume)
            ui.Field("_aiConversation").SetValue(window, new AiMessage[]
                { new("user", question), new("assistant", "I can look that up.") });

        var owner = new ProcessUsage(1234, 10, "PortOwnerFixture", 0);
        var sample = new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), 12, [owner], 0);
        window.Session.Record(sample, sample, connections: new NetworkConnectionsFrame(
            [new(1234, 10, TransportProtocol.Udp, new(IPAddress.Any, 47993))],
            NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success));
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);

        FinishWindowCheck(window.AskAiAsync(resume ? "proceed" : question, new AiClient(http, http),
            _ => throw new InvalidOperationException("The local port lookup tried to read a provider key.")));

        Assert.That(handler.Payloads, Is.Empty);
        var answer = ((AiChatLine[])panel.Transcript.ItemsSource)[^1];
        Assert.That(answer.Text, Does.Contain("Local port 47993").And.Contain("PortOwnerFixture · PID 1234 · UDP"));
        var saved = ((AiMessage[])ui.Field("_aiConversation").GetValue(window)!)[^1];
        Assert.That(saved.WinMonData, Is.EqualTo(answer.Text));
        Assert.That(saved.SnapshotApproval, Is.Null);
    }

    [Test]
    public void AskAiKeepsThePortOwnerAModelLookedUp()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        var owner = new ProcessUsage(1234, 10, "PortOwnerFixture", 0);
        var sample = new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), 12, [owner], 0);
        window.Session.Record(sample, sample, connections: new NetworkConnectionsFrame(
            [new(1234, 10, TransportProtocol.Udp, new(IPAddress.Any, 47993))],
            NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success));
        var requests = 0;
        using var handler = new UpdateTests.DelegateHandler(_ =>
        {
            var update = ++requests == 1
                ? """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"port_1","function":{"name":"read_winmon_data","arguments":"{\"scope\":\"port_owner\",\"port\":47993}"}}]}}]}"""
                : """{"choices":[{"delta":{"content":"PortOwnerFixture owns that port."}}]}""";
            return new(HttpStatusCode.OK) { Content = new StringContent($"data: {update}\n\ndata: [DONE]") };
        });
        using var http = new HttpClient(handler);

        FinishWindowCheck(window.AskAiAsync("Which app is holding my busy socket open?", new AiClient(http, http), _ => null));

        var saved = ((AiMessage[])ui.Field("_aiConversation").GetValue(window)!)[^1];
        Assert.That(saved.WinMonData, Does.Contain("PortOwnerFixture · PID 1234"));
        Assert.That(saved.PortOwner?.Identity, Is.EqualTo(owner.Identity));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AskAiPortProcessFollowUpUsesTheCurrentSampleOfTheSavedOwner(bool reused)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        var conversation = ui.Field("_aiConversation");
        var owner = new ProcessUsage(1234, 10, "PortOwnerFixture", 0);
        var sample = new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), 12, [owner], 0);
        window.Session.Record(sample, sample, connections: new NetworkConnectionsFrame(
            [new(1234, 10, TransportProtocol.Udp, new(IPAddress.Any, 47993))],
            NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success));
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        FinishWindowCheck(window.AskAiAsync("What process is using port 47993?", client, UnexpectedProviderKey));

        var messages = (AiMessage[])conversation.GetValue(window)!;
        Assert.That(messages[^1].PortOwner?.Identity, Is.EqualTo(owner.Identity));
        var saved = JsonSerializer.Serialize(messages.Select(AiSavedMessage.From).ToArray());
        var restored = JsonSerializer.Deserialize<AiSavedMessage[]>(saved)!;
        conversation.SetValue(window, restored.Select(message => message.Restore()).ToArray());

        var currentOwner = owner with { CpuPercent = 23.5, ThreadCount = 22 };
        if (reused)
            currentOwner = currentOwner with { CreationTicks = 11, Name = "ReplacementFixture" };
        var current = new MonitorSample(DateTimeOffset.UtcNow, 32, [currentOwner], 0);
        window.Session.Record(current, current);
        FinishWindowCheck(window.AskAiAsync("What can you tell me about that PID?", client, UnexpectedProviderKey));

        Assert.That(handler.Payloads, Is.Empty);
        var transcript = (AiChatLine[])panel.Transcript.ItemsSource;
        if (reused)
        {
            Assert.That(ui.Field("_aiStatus").GetValue(window),
                Is.EqualTo(Strings.Format(Strings.AiPortProcessChanged, owner.ProcessId)));
            Assert.That(transcript, Has.Length.EqualTo(2));
        }
        else
        {
            Assert.That(transcript, Has.Length.EqualTo(4));
            Assert.That(transcript[^1].Text, Does.Contain("PortOwnerFixture · PID 1234")
                .And.Contain($"CPU · {Strings.Format(Strings.PercentOneDecimal, currentOwner.CpuPercent)}")
                .And.Contain("Threads · 22"));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AskAiNamedApplicationAnswersLocallyFromTheFullProcessSample(bool allowData)
    {
        const string question = "What can you tell me about Dropbox app running on this computer?";
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(allowData ? AiDataMode.Review : AiDataMode.Off);
        var full = new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), 32,
        [
            new ProcessUsage(1234, 10, "Dropbox", 0.3, 256 * 1024 * 1024) { ImagePath = @"C:\private\Dropbox.exe" },
            new ProcessUsage(1235, 11, "DbxSvc", 0) { AppName = "Dropbox Service" },
            new ProcessUsage(1236, 12, "Unrelated", 17)
        ], 0);
        window.Session.Record(full with { Processes = [] }, full);
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);

        FinishWindowCheck(window.AskAiAsync(question, new AiClient(http, http), UnexpectedProviderKey));

        Assert.That(handler.Payloads, Is.Empty);
        var transcript = (AiChatLine[])panel.Transcript.ItemsSource;
        if (!allowData)
        {
            Assert.That(transcript, Is.Empty);
            Assert.That(panel.Status.Text, Is.EqualTo(Strings.AiPortProcessNeedsData));
            return;
        }
        Assert.That(transcript[^1].Text, Does.Contain("Dropbox · 2 processes")
            .And.Contain("Dropbox · PID 1234 · CPU 0.3%")
            .And.Contain("DbxSvc · PID 1235")
            .And.Not.Contain("Unrelated")
            .And.Not.Contain(@"C:\private"));
        Assert.That(transcript[^1].WinMonData, Is.EqualTo(transcript[^1].Text));
    }

    private static string UnexpectedProviderKey(AiPreferences _) =>
        throw new InvalidOperationException("The local process lookup tried to read a provider key.");
}
