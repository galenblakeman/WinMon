using System.Globalization;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static class AiSystemHealth
{
    internal const string AnswerGuidance =
        "Give a short answer about the requested readings. Compare measured disk latency and CPU or GPU temperature " +
        "with their displayed WinMon capture thresholds when relevant. Keep adapter-reported GPU warning and maximum " +
        "temperatures distinct from WinMon's capture reference. Copy the values and units exactly. Report unavailable " +
        "readings. Use only the thresholds explicitly shown. End with: This is one snapshot, and the capture thresholds " +
        "are reference points.";

    private static readonly IReadOnlyDictionary<CaptureMetric, double> References =
        CaptureRuleSetting.Defaults.ToDictionary(rule => rule.Metric, rule => rule.Threshold);

    internal static string? Capture(MonitorSample? sample, DateTimeOffset now, CpuTemperatureReading? temperature,
        bool temperatureEnabled, bool viewPaused)
    {
        var current = sample is { IsGap: false } && AiCurrentReadings.IsFresh(sample, now) ? sample : null;
        var resources = current?.Resources;
        var cpu = temperatureEnabled ? ThermalMetrics.Temperature(temperature?.Celsius) : null;
        var gpuReadings = GpuReadings(resources);
        var primary = current is null ? null : CaptureRules.Value(CaptureMetric.PrimaryDiskLatency, current);
        var secondary = current is null ? null : CaptureRules.Value(CaptureMetric.SecondaryDiskLatency, current);
        if (cpu is null && gpuReadings is null && primary is null && secondary is null) return null;

        var lines = new List<string>
        {
            Strings.AiSystemHealth,
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(now))
        };
        if (viewPaused) lines.Add(Strings.AiReadingsWhilePaused);
        AddDiskReadings(lines, resources, primary, secondary);
        AddCpuReading(lines, resources, cpu, temperatureEnabled);
        lines.AddRange(gpuReadings ?? [$"{Strings.GPU} · {Strings.DetailTemperature} · {Strings.Unavailable}"]);
        return string.Join("\n", lines);
    }

    private static string[]? GpuReadings(ResourceSample? resources)
    {
        if (resources is null) return null;
        var lines = new List<string>();
        var selected = ThermalMetrics.Gpu(resources);
        if (!string.IsNullOrEmpty(resources.GpuId))
        {
            var primary = FormatGpu(Strings.GPU, selected, GaugeReadoutText.GpuClock(resources.GpuGraphicsClockMhz));
            if (primary is not null)
            {
                if (selected is not null) lines.Add(AiSkillData.PublicName(selected.Name));
                lines.AddRange(primary);
            }
        }
        foreach (var adapter in resources.GpuThermals.Where(adapter => adapter.AdapterId != resources.GpuId)
                     .DistinctBy(adapter => adapter.AdapterId).Take(16))
        {
            var label = $"{Strings.GPU} ({AiSkillData.PublicName(adapter.Name)})";
            if (FormatGpu(label, adapter, null) is { } other) lines.AddRange(other);
        }
        return lines.Count > 0 ? lines.ToArray() : null;
    }

    private static string[]? FormatGpu(string label, GpuThermalReading? thermal, string? clock)
    {
        var temperature = ThermalMetrics.Temperature(thermal?.TemperatureCelsius);
        var warning = ThermalMetrics.Temperature(thermal?.WarningCelsius);
        var maximum = ThermalMetrics.Temperature(thermal?.MaxCelsius);
        var fan = thermal?.FanRpm is >= 0 and < double.PositiveInfinity and var rpm
            ? Strings.Format(Strings.TemperatureFanRpmValue, rpm) : null;
        if (temperature is null && warning is null && maximum is null && fan is null && clock is null) return null;

        var current = temperature is { } value
            ? WithReference(CaptureMetric.GpuTemperature, value, Temperature) : Strings.Unavailable;
        return
        [
            $"{label} · {Strings.DetailTemperature} · {current}",
            $"{label} · {Strings.DetailFanSpeed} · {fan ?? Strings.Unavailable}",
            $"{label} · {Strings.DetailClockSpeed} · {clock ?? Strings.Unavailable}",
            $"{label} · {Strings.AiGpuAdapterWarningTemperature} · {(warning is { } warn ? Temperature(warn) : Strings.Unavailable)}",
            $"{label} · {Strings.AiGpuAdapterMaximumTemperature} · {(maximum is { } max ? Temperature(max) : Strings.Unavailable)}"
        ];
    }

    private static void AddDiskReadings(List<string> lines, ResourceSample? resources, double? primary, double? secondary)
    {
        lines.Add(Disk(Strings.FlightRecorderTrendPrimaryDisk, CaptureMetric.PrimaryDiskLatency,
            primary, resources?.DiskActivePercent, resources?.DiskQueueLength));
        if (!string.IsNullOrEmpty(resources?.SecondaryDiskName))
            lines.Add(Disk(Strings.FlightRecorderTrendSecondaryDisk, CaptureMetric.SecondaryDiskLatency,
                secondary, resources.SecondaryDiskActivePercent, resources.SecondaryDiskQueueLength));
    }

    private static void AddCpuReading(List<string> lines, ResourceSample? resources, double? cpu, bool temperatureEnabled)
    {
        var cpuText = cpu is { } value
            ? WithReference(CaptureMetric.CpuTemperature, value, Temperature)
            : temperatureEnabled ? Strings.CpuTemperatureMonitoringUnavailable : Strings.CpuTemperatureMonitoringDisabled;
        lines.Add($"{Strings.DetailCpuTemperature} · {cpuText}");
        if (resources?.CpuPerformanceLimitPercent is >= 0 and < 100 and var limit)
            lines.Add($"{Strings.DetailPerformanceLimit} · {Strings.Format(Strings.PercentOneDecimal, limit)}");
    }

    private static string Disk(string name, CaptureMetric metric, double? latency, double? active, double? queue)
    {
        var response = latency is { } value
            ? WithReference(metric, value, CaptureReportText.Latency)
            : Strings.Unavailable;
        var line = $"{name} · {Strings.DetailAverageResponse} · {response}";
        if (active is >= 0 and <= 100)
            line += $" · {Strings.DetailActiveTime} {Strings.Format(Strings.PercentOneDecimal, active)}";
        if (queue is >= 0 and < double.PositiveInfinity)
            line += $" · {Strings.DetailQueueLength} {queue.Value.ToString("0.0", CultureInfo.CurrentCulture)}";
        return line;
    }

    private static string WithReference(CaptureMetric metric, double reading, Func<double, string> format)
    {
        var reference = References[metric];
        var comparison = reading >= reference ? Strings.AiHealthAtReference : Strings.AiHealthBelowReference;
        return $"{format(reading)} · {Strings.Format(comparison, format(reference))}";
    }

    private static string Temperature(double value) =>
        Strings.Format(Strings.TemperatureCelsiusValue, value.ToString("0.##", CultureInfo.CurrentCulture));
}
