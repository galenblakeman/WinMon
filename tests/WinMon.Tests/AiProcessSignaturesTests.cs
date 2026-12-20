using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiProcessSignaturesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 21, 0, 0, TimeSpan.Zero);

    private static readonly MonitorSample Sample = new(Now.AddSeconds(-1), 10,
    [
        new ProcessUsage(41, 7, "Codex", 0), new ProcessUsage(42, 8, "Codex", 0), new ProcessUsage(43, 9, "Codex", 0),
        new ProcessUsage(50, 1, "Other", 0)
    ], 0);

    private static ProcessSignature Fake(int pid, long creation) => pid switch
    {
        41 => new(ProcessSignatureStatus.Verified, "Example Publisher"),
        42 => new(ProcessSignatureStatus.NotSigned, null),
        _ => new(ProcessSignatureStatus.Unavailable, null)
    };

    [Test]
    public async Task ReportsEachMatchingProcessSignature()
    {
        var text = await AiProcessSignatures.ReadAsync("Codex.exe", null, Sample, Now, CancellationToken.None, Fake);

        Assert.That(text, Does.Contain(Strings.Format(Strings.ConnectionsProcessCount, 3))
            .And.Contain($"Codex · PID 41 · {Strings.Format(Strings.ProcessSignatureVerified, "Example Publisher")}")
            .And.Contain($"Codex · PID 42 · {Strings.ProcessSignatureNotSigned}")
            .And.Contain($"Codex · PID 43 · {Strings.Unavailable}")
            .And.Not.Contain("PID 50"));
    }

    [Test]
    public async Task ReadsOnePidAndPassesItsStartTime()
    {
        long? creation = null;
        var text = await AiProcessSignatures.ReadAsync(null, 42, Sample, Now, CancellationToken.None,
            (pid, ticks) => { creation = ticks; return Fake(pid, ticks); });

        Assert.That(text, Does.StartWith("Codex · PID 42").And.Contain(Strings.ProcessSignatureNotSigned));
        Assert.That(creation, Is.EqualTo(8));
        Assert.That(await AiProcessSignatures.ReadAsync("Missing", null, Sample, Now, CancellationToken.None, Fake),
            Does.Contain(Strings.CliNoMatches));
        Assert.That(await AiProcessSignatures.ReadAsync("Codex", null, Sample, Now.AddSeconds(4), CancellationToken.None, Fake),
            Is.Null);
    }

    [TestCase("""{"scope":"process_signature","application":"Codex"}""", true)]
    [TestCase("""{"scope":"process_signature","pid":42}""", true)]
    [TestCase("""{"scope":"process_signature"}""", false)]
    public void ModelToolNeedsAnApplicationOrPid(string json, bool valid)
    {
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new { type = "tool_use", id = "case_1", name = "read_winmon_data",
                input = JsonSerializer.Deserialize<JsonElement>(json) }
        }));
        var tool = new AiDataTool(AiDataSources.ProcessSignature);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        if (valid)
            Assert.That(tool.Complete().Single().Request.Sources, Is.EqualTo(AiDataSources.ProcessSignature));
        else
            Assert.That(() => tool.Complete(), Throws.TypeOf<AiException>());
    }
}
