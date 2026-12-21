using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiAppPortsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 21, 0, 0, TimeSpan.Zero);

    private static NetworkConnectionsFrame Frame(params NetworkConnection[] rows) =>
        new(rows, NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success);

    private static MonitorSample Sample(params ProcessUsage[] processes) => new(Now.AddSeconds(-1), 10, processes, 0);

    [Test]
    public void ListsListenersOfEveryMatchingProcessWithoutAddresses()
    {
        var sample = Sample(new ProcessUsage(41, 1, "Codex", 0), new ProcessUsage(42, 1, "Codex", 0),
            new ProcessUsage(50, 1, "Other", 0));
        var frame = Frame(
            new(41, 1, TransportProtocol.Tcp, new(IPAddress.Loopback, 47993), null, TcpState.Listen),
            new(41, 1, TransportProtocol.Tcp, new(IPAddress.Parse("192.0.2.10"), 50001),
                new(IPAddress.Parse("198.51.100.7"), 443), TcpState.Established),
            new(41, 1, TransportProtocol.Tcp, new(IPAddress.Parse("192.0.2.10"), 50002),
                new(IPAddress.Parse("198.51.100.7"), 443), TcpState.Established),
            new(42, 1, TransportProtocol.Udp, new(IPAddress.Any, 5353)),
            new(41, 1, TransportProtocol.Udp, new(IPAddress.IPv6Any, 5353)),
            new(42, 9, TransportProtocol.Tcp, new(IPAddress.Any, 47994), null, TcpState.Listen),
            new(50, 1, TransportProtocol.Tcp, new(IPAddress.Any, 47995), null, TcpState.Listen));

        var text = AiAppPorts.Read("Codex.exe", null, sample, frame, Now);

        Assert.That(text, Does.Contain(Strings.Format(Strings.ConnectionsProcessCount, 2))
            .And.Contain(Strings.AiAppPortsListening)
            .And.Contain("TCP 47993 · PID 41")
            .And.Contain("UDP 5353 · PID 41, PID 42")
            .And.Contain(Strings.Format(Strings.AiAppPortsOtherTcp, $"{Strings.ConnectionsTcpStateEstablished} 2"))
            .And.Not.Contain("47994").And.Not.Contain("47995")
            .And.Not.Contain("192.0.2.10").And.Not.Contain("198.51.100.7").And.Not.Contain("127.0.0.1"));
        Assert.That(AiAppPorts.Read(null, 42, sample, frame, Now), Does.Contain("Codex · PID 42")
            .And.Contain("UDP 5353 · PID 42").And.Not.Contain("47993").And.Not.Contain("PID 41"));
        Assert.That(text!.IndexOf("TCP 47993", StringComparison.Ordinal),
            Is.LessThan(text.IndexOf("UDP 5353", StringComparison.Ordinal)));
    }

    [Test]
    public void MatchesCandidateLifetimesAndIgnoresUnrelatedEndpoints()
    {
        var sample = Sample(new(41, 1, "Codex", 0), new(41, 2, "Codex", 0), new(42, 0, "Codex", 0));
        var unrelated = Enumerable.Range(1000, 2000).Select(pid =>
            new NetworkConnection(pid, 2, TransportProtocol.Udp, new(IPAddress.Loopback, 51000)));
        NetworkConnection[] endpoints =
        [
            new(41, 2, TransportProtocol.Udp, new(IPAddress.Loopback, 51001)),
            new(41, null, TransportProtocol.Udp, new(IPAddress.Loopback, 51002)),
            new(42, 9, TransportProtocol.Udp, new(IPAddress.Loopback, 51003)),
            new(41, 3, TransportProtocol.Udp, new(IPAddress.Loopback, 51004))
        ];

        Assert.That(AiAppPorts.Read("Codex", null, sample, Frame([.. unrelated, .. endpoints]), Now),
            Does.Contain("UDP 51001 · PID 41").And.Contain("UDP 51002 · PID 41").And.Contain("UDP 51003 · PID 42")
                .And.Not.Contain("UDP 51000").And.Not.Contain("UDP 51004"));
    }

    [Test]
    public void SaysWhenTheAppHasNoListenersOrIsNotRunning()
    {
        var sample = Sample(new ProcessUsage(41, 1, "Codex", 0));
        var outbound = Frame(new NetworkConnection(41, 1, TransportProtocol.Tcp, new(IPAddress.Loopback, 50001),
            new(IPAddress.Loopback, 443), TcpState.Established));

        Assert.That(AiAppPorts.Read("Codex", null, sample, outbound, Now),
            Does.Contain(Strings.AiAppPortsNoListeners).And.Not.Contain(Strings.AiAppPortsListening));
        Assert.That(AiAppPorts.Read("Missing", null, sample, outbound, Now), Does.Contain(Strings.CliNoMatches));
    }

    [Test]
    public void StaleOrUnavailableReadingsReturnNothing()
    {
        var sample = Sample(new ProcessUsage(41, 1, "Codex", 0));
        Assert.That(AiAppPorts.Read("Codex", null, sample, Frame(), Now.AddSeconds(4)), Is.Null);
        Assert.That(AiAppPorts.Read("Codex", null, sample, null, Now), Is.Null);
        Assert.That(AiAppPorts.Read("Codex", null, null, Frame(), Now), Is.Null);
    }

    [TestCase("""{"scope":"app_ports","application":"Codex"}""", true)]
    [TestCase("""{"scope":"app_ports","pid":34028}""", true)]
    [TestCase("""{"scope":"app_ports"}""", false)]
    [TestCase("""{"scope":"app_ports","application":"Codex","pid":34028}""", false)]
    [TestCase("""{"scope":"app_ports","application":"Codex","metric":"cpu"}""", false)]
    public void ModelToolRequiresAnApplicationForAppPorts(string json, bool valid)
    {
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new { type = "tool_use", id = "case_1", name = "read_winmon_data",
                input = JsonSerializer.Deserialize<JsonElement>(json) }
        }));
        var tool = new AiDataTool(AiDataSources.AppPorts);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        if (valid)
            Assert.That(tool.Complete().Single().Request, Is.EqualTo(json.Contains("pid", StringComparison.Ordinal)
                ? new AiSkillRequest(AiDataSources.AppPorts, ProcessId: 34028)
                : new AiSkillRequest(AiDataSources.AppPorts, Application: "Codex")));
        else
            Assert.That(tool.Complete().Single().Rejection, Is.Not.Null);
    }
}
