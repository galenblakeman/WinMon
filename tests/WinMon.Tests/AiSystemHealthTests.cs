using System.Net.Http;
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
    [TestCase("How hot is my GPU right now?", (int)AiDataSources.SystemHealth)]
    [TestCase("What's my GPU temp?", (int)AiDataSources.SystemHealth)]
    [TestCase("Is my graphics card overheating?", (int)AiDataSources.SystemHealth)]
    [TestCase("How fast is my GPU fan spinning?", (int)AiDataSources.SystemHealth)]
    [TestCase("Show the current GPU clock speed", (int)AiDataSources.SystemHealth)]
    [TestCase("What are my GPU's warning and maximum temperatures?", (int)AiDataSources.SystemHealth)]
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
    public void GpuOnlyHealthReportsAllAdaptersWithoutAssigningSelectedClockToOthers()
    {
        var readings = new ResourceSample
        {
            GpuId = "selected",
            GpuGraphicsClockMhz = 1675,
            GpuThermals =
            [
                new("other", "Other GPU", 99, 915, null, 75, 98),
                new("selected", "Selected GPU", 67, 0, null, 83, 95)
            ]
        };
        var sample = Sample() with { Resources = readings };
        var context = AiSystemHealth.Capture(sample, Now, null, false, false);
        var selected = Strings.Format(Strings.TemperatureCelsiusValue, 67);
        Assert.That(context, Does.Contain($"{Strings.GPU} · {Strings.DetailTemperature} · {selected}")
            .And.Contain($"{Strings.DetailFanSpeed} · {Strings.Format(Strings.TemperatureFanRpmValue, 0)}")
            .And.Contain($"{Strings.DetailClockSpeed} · {GaugeReadoutText.GpuClock(1675)}")
            .And.Contain($"{Strings.AiGpuAdapterWarningTemperature} · {Strings.Format(Strings.TemperatureCelsiusValue, 83)}")
            .And.Contain($"{Strings.AiGpuAdapterMaximumTemperature} · {Strings.Format(Strings.TemperatureCelsiusValue, 95)}")
            .And.Contain($"{Strings.GPU} (Other GPU) · {Strings.DetailTemperature} · {Strings.Format(Strings.TemperatureCelsiusValue, 99)}")
            .And.Contain($"{Strings.GPU} (Other GPU) · {Strings.DetailFanSpeed} · {Strings.Format(Strings.TemperatureFanRpmValue, 915)}")
            .And.Contain($"{Strings.GPU} (Other GPU) · {Strings.DetailClockSpeed} · {Strings.Unavailable}"));
        Assert.That(AiSystemHealth.Capture(sample, Now.AddSeconds(4), null, false, false), Is.Null);
        Assert.That(AiSystemHealth.Capture(sample with
            { Resources = readings with { GpuId = "missing", GpuGraphicsClockMhz = null } },
            Now, null, false, false), Does.Contain("Other GPU"));
    }

    [Test]
    public void GpuClockIsAvailableWithoutThermalTelemetry()
    {
        var sample = Sample() with { Resources = new() { GpuId = "selected", GpuGraphicsClockMhz = 1400 } };
        Assert.That(AiSystemHealth.Capture(sample, Now, null, false, false),
            Does.Contain($"{Strings.DetailClockSpeed} · {GaugeReadoutText.GpuClock(1400)}")
                .And.Contain($"{Strings.AiGpuAdapterMaximumTemperature} · {Strings.Unavailable}"));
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
        Assert.That(bad.Complete().Single().Rejection, Is.Not.Null);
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

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void AskAiGpuTemperatureSendsTheSelectedLiveReading()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        window.Preferences = window.Preferences with
        {
            AllowWinMonData = true,
            Ai = new AiPreferences { Enabled = true, Provider = AiProvider.Ollama, LocalModel = "fixture" }
        };
        using var handler = new UsageReplyHandler(answer: "The GPU is at 67 °C.");
        using var http = new HttpClient(handler);
        TestDispatcher.Run(() => window.AskAi.AskAiAsync("What are my GPU's warning and maximum temperatures?",
            new AiClient(http, http), _ => null, () =>
            new MonitorSample(DateTimeOffset.UtcNow.AddMilliseconds(-100), null, [], 0)
            {
                Resources = new() { GpuId = "private-gpu-id", GpuThermals = [new("private-gpu-id", "GPU", 67, 1220, null, 81, 95)] }
            }));

        using var request = JsonDocument.Parse(handler.Payloads.Single());
        Assert.That(request.RootElement.TryGetProperty("tools", out _), Is.False);
        var prompt = request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
        var reading = Strings.Format(Strings.TemperatureCelsiusValue, 67);
        Assert.That(prompt, Does.Contain($"{Strings.GPU} · {Strings.DetailTemperature} · {reading}")
            .And.Contain($"{Strings.AiGpuAdapterMaximumTemperature} · {Strings.Format(Strings.TemperatureCelsiusValue, 95)}")
            .And.Not.Contain("private-gpu-id"));
    }
}
