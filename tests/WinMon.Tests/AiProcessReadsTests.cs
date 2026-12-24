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
    public void TimedSampleRequiresAValidBoundedDurationAndOptionalPid()
    {
        Assert.That(Parse(AiDataSources.SamplePerformance, """{"scope":"sample_performance","duration_seconds":30,"pid":42}"""),
            Is.EqualTo(new AiSkillRequest(AiDataSources.SamplePerformance, ProcessId: 42, DurationSeconds: 30)));
        Assert.That(Call(AiDataSources.SamplePerformance, """{"scope":"sample_performance","duration_seconds":61}""").Rejection, Is.Not.Null);
        Assert.That(Call(AiDataSources.SamplePerformance, """{"scope":"sample_performance","duration_seconds":30,"pid":0}""").Rejection, Is.Not.Null);
        Assert.That(Call(AiDataSources.SamplePerformance, """{"scope":"sample_performance","duration_seconds":30,"application":" "}""").Rejection, Is.Not.Null);
        Assert.That(Call(AiDataSources.SamplePerformance, """{"scope":"sample_performance","duration_seconds":30,"pid":42,"application":"Codex"}""").Rejection,
            Is.Not.Null);
        Assert.That(Call(AiDataSources.RecorderStatus, """{"scope":"recorder_status","duration_seconds":30}""").Rejection, Is.Not.Null);
        Assert.That(Parse(AiDataSources.RecorderStatus, """{"scope":"recorder_status"}""").Sources, Is.EqualTo(AiDataSources.RecorderStatus));
        Assert.That(AiDataIntent.Identify("Sample PID 42 for 30 seconds"), Is.EqualTo(
            new AiSkillRequest(AiDataSources.SamplePerformance, ProcessId: 42, DurationSeconds: 30)));
        Assert.That(AiDataIntent.Identify("Is background collection working?").Sources, Is.EqualTo(AiDataSources.RecorderStatus));
    }

    [Test]
    public void ThreadAndHandleRankingsAreLiveOnly()
    {
        Assert.That(AiDataIntent.Identify("Show top processes by threads"),
            Is.EqualTo(new AiSkillRequest(AiDataSources.LivePerformance, AiSkillMetric.Threads)));
        Assert.That(Parse(AiDataSources.LivePerformance, """{"scope":"live_performance","metric":"handles"}"""),
            Is.EqualTo(new AiSkillRequest(AiDataSources.LivePerformance, AiSkillMetric.Handles)));
        Assert.That(Call(AiDataSources.AppUsage, """{"scope":"app_usage","metric":"handles"}""").Rejection, Is.Not.Null);
        var sample = new MonitorSample(Now.AddSeconds(-1), 10,
            [new ProcessUsage(1, 1, "many-handles", 1) { HandleCount = 400, ThreadCount = 2 },
                new ProcessUsage(2, 2, "many-threads", 2) { HandleCount = 10, ThreadCount = 30 }], 0);
        var handles = AiSkillData.LivePerformance(sample, Now, false, AiSkillMetric.Handles)!;
        var threads = AiSkillData.LivePerformance(sample, Now, false, AiSkillMetric.Threads)!;
        Assert.That(handles.IndexOf("many-handles", StringComparison.Ordinal),
            Is.LessThan(handles.IndexOf("many-threads", StringComparison.Ordinal)));
        Assert.That(threads.IndexOf("many-threads", StringComparison.Ordinal),
            Is.LessThan(threads.IndexOf("many-handles", StringComparison.Ordinal)));
    }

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

    [Test]
    public void ProcessDetailsNameTheParentOrSayItExited()
    {
        var sample = new MonitorSample(Now.AddSeconds(-1), 10,
        [
            new ProcessUsage(20, 5, "devenv.exe", 1),
            new ProcessUsage(10, 10, "dotnet.exe", 1) { ParentProcessId = 20 },
            new ProcessUsage(11, 10, "dotnet.exe", 1) { ParentProcessId = 30 },
            // PID 40 was reused by a process that started after the child, so the real parent is gone.
            new ProcessUsage(40, 15, "notepad.exe", 1),
            new ProcessUsage(12, 10, "dotnet.exe", 1) { ParentProcessId = 40 }
        ], 0);

        var (details, _) = AiLiveProcessDetails.ReadApplication("dotnet", sample, Now);
        Assert.That(details, Does.Contain($"PID 10 · {Strings.CPU} 1.0% · ").And.Contain("Parent process devenv.exe · PID 20")
            .And.Contain("Parent process PID 30 · no longer running").And.Contain("Parent process PID 40 · no longer running"));
        Assert.That(AiLiveProcessDetails.ReadProcess(11, sample with { CompactedProcesses = 1 }, Now).Snapshot,
            Does.Contain("Parent process · Unavailable"), "A compacted sample may have dropped a running parent.");
    }
}
