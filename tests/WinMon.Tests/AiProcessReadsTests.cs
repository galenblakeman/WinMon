using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiProcessReadsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 21, 0, 0, TimeSpan.Zero);

    private static AiDataCall Call(AiDataSources source, string json)
    {
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new { type = "tool_use", id = "case_1", name = "read_winmon_data",
                input = JsonSerializer.Deserialize<JsonElement>(json) }
        }));
        var tool = new AiDataTool(source);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        return tool.Complete().Single();
    }

    private static AiSkillRequest Parse(AiDataSources source, string json) => Call(source, json).Request;

    [Test]
    public void ModelToolReadsProcessDetailsByNameOrPid()
    {
        Assert.That(Parse(AiDataSources.ProcessDetails, """{"scope":"process_details","application":"Codex"}"""),
            Is.EqualTo(new AiSkillRequest(AiDataSources.ProcessDetails, Application: "Codex")));
        Assert.That(Parse(AiDataSources.ProcessDetails, """{"scope":"process_details","pid":34028}"""),
            Is.EqualTo(new AiSkillRequest(AiDataSources.ProcessDetails, ProcessId: 34028)));
        Assert.That(Call(AiDataSources.ProcessDetails, """{"scope":"process_details"}""").Rejection, Is.Not.Null);
    }

    [TestCase("""{"scope":"port_owner","port":8009}""", 8009)]
    [TestCase("""{"scope":"port_owner","port":0}""", null)]
    [TestCase("""{"scope":"port_owner","port":65536}""", null)]
    [TestCase("""{"scope":"port_owner"}""", null)]
    [TestCase("""{"scope":"port_owner","port":8009,"pid":1}""", null)]
    public void ModelToolReadsPortOwnerOnlyWithOneValidPort(string json, int? port)
    {
        if (port is { } expected)
            Assert.That(Parse(AiDataSources.PortOwner, json), Is.EqualTo(new AiSkillRequest(AiDataSources.PortOwner, Port: expected)));
        else
            Assert.That(Call(AiDataSources.PortOwner, json).Rejection, Is.Not.Null);
    }

    [Test]
    public void PidDetailsReadOneLiveProcess()
    {
        var sample = new MonitorSample(Now.AddSeconds(-1), 10,
            [new ProcessUsage(34028, 1, "Codex", 2.5), new ProcessUsage(41, 1, "Other", 1)], 0);

        var (details, _) = AiLiveProcessDetails.ReadProcess(34028, sample, Now);
        Assert.That(details, Does.Contain("Codex · PID 34028").And.Not.Contain("Other"));
        Assert.That(AiLiveProcessDetails.ReadProcess(99, sample, Now), Is.EqualTo(((string?)null, Strings.CliNoMatches)));
        Assert.That(AiLiveProcessDetails.ReadProcess(34028, sample, Now.AddSeconds(4)),
            Is.EqualTo(((string?)null, Strings.AiReadingsUnavailable)));
    }
}
