using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiSystemHealthTests
{
    [TestCase("Show CPU temperature yesterday at 14:30", "yesterday 14:30")]
    [TestCase("Show disk latency yesterday at 13:42", "yesterday 13:42")]
    public void HistoricalHealthQuestionsUseHistoryOrAskForATime(string question, string? expectedTime)
    {
        var request = AiDataIntent.Identify(question);
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.History));
        Assert.That(AiQuestionRange.Resolve(request, question, Now, TimeZoneInfo.Utc)?.HistoryTime, Is.EqualTo(expectedTime));
        Assert.That(AiQuestionRange.Resolve(new(AiDataSources.SystemHealth), question, Now, TimeZoneInfo.Utc), Is.Null);
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 18, 18, 0, 0, TimeSpan.Zero);
    private static readonly CpuTemperatureReading Cpu = new(Guid.NewGuid(), "private-hardware-id", "CPU",
        "private-sensor-id", "Package", 89, "fixture");

    [TestCase("Is the disk slow or the CPU hot?", (int)AiDataSources.SystemHealth)]
    [TestCase("How hot is my CPU right now?", (int)AiDataSources.SystemHealth)]
    [TestCase("Show disk latency", (int)AiDataSources.SystemHealth)]
    [TestCase("What is disk latency?", (int)AiDataSources.None)]
    [TestCase("What happened around 2:15 p.m. local time today?", (int)AiDataSources.History)]
    public void RoutesLiveHealthQuestionsAndPreservesGeneralAndHistoryQuestions(string question, int source) =>
        Assert.That(AiDataIntent.Identify(question).Sources, Is.EqualTo((AiDataSources)source));

    [Test]
    public void FormatsBothVolumesAndFreshTemperatureWithWinMonReferences()
    {
        var context = AiSystemHealth.Capture(Sample(), Now, Cpu, true, true);
        Assert.That(context, Does.Contain(Strings.AiReadingsWhilePaused)
            .And.Contain(Strings.FlightRecorderTrendPrimaryDisk)
            .And.Contain(CaptureReportText.Latency(36))
            .And.Contain(Strings.Format(Strings.AiHealthAtReference, CaptureReportText.Latency(25)))
            .And.Contain(Strings.FlightRecorderTrendSecondaryDisk)
            .And.Contain(CaptureReportText.Latency(2.4))
            .And.Contain(Strings.Format(Strings.AiHealthBelowReference, CaptureReportText.Latency(25)))
            .And.Contain(Strings.Format(Strings.TemperatureCelsiusValue, 89))
            .And.Contain(Strings.Format(Strings.AiHealthAtReference, Strings.Format(Strings.TemperatureCelsiusValue, 85)))
            .And.Contain(Strings.DetailPerformanceLimit)
            .And.Not.Contain("private-sensor-id").And.Not.Contain("private-hardware-id"));
    }

    [Test]
    public void HandlesPartialAndStaleReadingsWithoutReusingHeldTemperature()
    {
        var snapshot = Sample();
        Assert.That(AiSystemHealth.Capture(snapshot, Now, null, true, false),
            Does.Contain(Strings.CpuTemperatureMonitoringUnavailable)
                .And.Contain(CaptureReportText.Latency(36))
                .And.Not.Contain(Strings.Format(Strings.TemperatureCelsiusValue, 89)));
        Assert.That(AiSystemHealth.Capture(snapshot, Now, Cpu, false, false),
            Does.Contain(Strings.CpuTemperatureMonitoringDisabled));
        Assert.That(AiSystemHealth.Capture(snapshot, Now.AddSeconds(4), Cpu, true, false),
            Does.Contain(Strings.Unavailable).And.Not.Contain(CaptureReportText.Latency(36)));
        Assert.That(AiSystemHealth.Capture(snapshot with { IsGap = true }, Now, null, true, false), Is.Null);
        Assert.That(AiSystemHealth.Capture(snapshot, Now.AddSeconds(4), null, true, false), Is.Null);
    }

    [Test]
    public void ToolRequiresOnlyTheSystemHealthScope()
    {
        using var valid = JsonDocument.Parse("""{"content_block":{"type":"tool_use","id":"health_1","name":"read_winmon_data","input":{"scope":"system_health"}}}""");
        using var invalid = JsonDocument.Parse("""{"content_block":{"type":"tool_use","id":"health_1","name":"read_winmon_data","input":{"scope":"system_health","metric":"cpu"}}}""");
        var tool = new AiDataTool(AiDataSources.SystemHealth);
        tool.ObserveClaude(valid.RootElement, "content_block_start");
        Assert.That(tool.Complete().Single().Request, Is.EqualTo(new AiSkillRequest(AiDataSources.SystemHealth)));
        var bad = new AiDataTool(AiDataSources.SystemHealth);
        bad.ObserveClaude(invalid.RootElement, "content_block_start");
        Assert.Throws<AiException>(() => bad.Complete());
    }

    private static MonitorSample Sample() => new(Now, 75, [], 0)
    {
        Resources = new()
        {
            CpuTemperature = Cpu, CpuPerformanceLimitPercent = 80,
            DiskName = "C:", DiskResponseSeconds = 0.036, DiskActivePercent = 92, DiskQueueLength = 3,
            SecondaryDiskName = "D:", SecondaryDiskResponseSeconds = 0.0024
        }
    };
}
