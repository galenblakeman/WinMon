using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;

namespace WinMon.Tests;

public sealed class AiDetailedHistoryTests
{
    private static readonly DateTimeOffset Peak = new(2026, 12, 22, 14, 19, 8, TimeSpan.Zero);

    [Test]
    public void ExactObservationKeepsCorrelatedResourcesIdentityZeroAndMissingValues()
    {
        var observation = new MonitorSample(Peak.AddMilliseconds(250), 90.4296875,
            [new ProcessUsage(22096, 987654321, "vmmem", 71.240234375) { GpuPercent = null }], 0)
        {
            IntervalSeconds = 1,
            Resources = new ResourceSample
            {
                TotalMemoryBytes = 1_000_000_000, UsedMemoryBytes = 687_511_243,
                DiskName = "C:", DiskActivePercent = 4.438349915593193,
                DiskReadBytesPerSecond = 1684304.486613094,
                DiskWriteBytesPerSecond = 7865518.654534183,
                SecondaryDiskName = "D:", SecondaryDiskActivePercent = null,
                GpuId = "gpu-basic", GpuName = "Microsoft Basic Render Driver", GpuEngine = "3D", GpuPercent = 0
            }
        };
        MonitorSample[] samples =
        [
            new(Peak.AddMilliseconds(-1), 100, [], 0), observation,
            new(Peak.AddSeconds(1), 99, [], 0)
        ];

        var result = AiDetailedHistory.Capture(samples, Peak, Peak.AddSeconds(1));

        Assert.That(result.Context, Does.Contain("observationUtc=2026-12-22T14:19:08.2500000+00:00")
            .And.Contain("cpuPercent=90.4296875")
            .And.Contain("physicalMemoryPercent=68.7511243")
            .And.Contain("primaryDisk name=C:")
            .And.Contain("activePercent=4.438349915593193")
            .And.Contain("readBytesPerSecond=1684304.486613094")
            .And.Contain("writeBytesPerSecond=7865518.654534183")
            .And.Contain("secondaryDisk name=D: · activePercent=unavailable")
            .And.Contain("name=Microsoft Basic Render Driver")
            .And.Contain("percent=0")
            .And.Contain("name=vmmem · pid=22096 · startToken=987654321")
            .And.Not.Contain("cpuPercent=100")
            .And.Not.Contain("cpuPercent=99"));
    }

    [Test]
    public void DetailedHistoryToolAcceptsOffsetBoundsWithoutWideningThem()
    {
        using var block = JsonDocument.Parse("""
            {"content_block":{"type":"tool_use","id":"detail","name":"read_winmon_data","input":{
              "scope":"detailed_history","start":"2026-12-22T08:19:08-06:00","end":"2026-12-22T08:19:09-06:00"}}}
            """);
        var tool = new AiDataTool(AiDataSources.DetailedHistory);
        tool.ObserveClaude(block.RootElement, "content_block_start");

        var request = tool.Complete().Single().Request;
        var range = AiQuestionRange.ResolveModelRequest(request, "Use only that exact second.",
            Peak.AddHours(1), TimeZoneInfo.Utc);

        Assert.Multiple(() =>
        {
            Assert.That(request.Sources, Is.EqualTo(AiDataSources.DetailedHistory));
            Assert.That(range?.HistoryStart, Is.EqualTo(Peak));
            Assert.That(range?.HistoryEnd, Is.EqualTo(Peak.AddSeconds(1)));
        });
    }

    [Test]
    public void SameTimeFollowUpUsesTheStoredObservationInsteadOfReconstructingReplyText()
    {
        AiMessage[] conversation =
        [
            new("user", "What was the highest CPU usage?"),
            new AiMessage("assistant", "The peak was earlier.")
                { Lead = new AiLead(Peak.AddMilliseconds(250), CaptureMetric.Cpu, "vmmem") }
        ];

        var request = AiObservationReference.Resolve("What happened at the same time?", conversation);

        Assert.Multiple(() =>
        {
            Assert.That(request?.Sources, Is.EqualTo(AiDataSources.DetailedHistory));
            Assert.That(request?.Start, Is.EqualTo("2026-12-22T14:19:08.0000000+00:00"));
            Assert.That(request?.End, Is.EqualTo("2026-12-22T14:19:09.0000000+00:00"));
        });
    }

    [Test]
    public void AmbiguousLocalBoundsRequireAnExplicitOffset()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time");
        var request = new AiSkillRequest(AiDataSources.DetailedHistory,
            Start: "2026-11-01T01:30:00", End: "2026-11-01T01:30:01");

        Assert.That(AiQuestionRange.ResolveModelRequest(request, "Use that exact second.",
            new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero), zone), Is.Null);
    }
}
