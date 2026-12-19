using System.Globalization;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static class AiSystemHealth
{
    internal const string AnswerGuidance =
        "Give a short answer. List each disk's measured latency and its comparison to the displayed WinMon capture " +
        "threshold, then do the same for CPU temperature. Copy the values and units exactly. Report unavailable " +
        "readings. Use only the thresholds explicitly shown. End with: This is one snapshot, and the capture thresholds " +
        "are reference points.";

    private static readonly IReadOnlyDictionary<CaptureMetric, double> References =
        CaptureRuleSetting.Defaults.ToDictionary(rule => rule.Metric, rule => rule.Threshold);

    internal static string? Capture(MonitorSample? sample, DateTimeOffset now, CpuTemperatureReading? temperature,
        bool temperatureEnabled, bool viewPaused)
    {
        var current = sample is { IsGap: false } && AiCurrentReadings.IsFresh(sample, now) ? sample : null;
        var cpu = temperatureEnabled ? ThermalMetrics.Temperature(temperature?.Celsius) : null;
        var primary = current is null ? null : CaptureRules.Value(CaptureMetric.PrimaryDiskLatency, current);
        var secondary = current is null ? null : CaptureRules.Value(CaptureMetric.SecondaryDiskLatency, current);
        if (cpu is null && primary is null && secondary is null) return null;

        var resources = current?.Resources;
        var lines = new List<string>
        {
            Strings.AiSystemHealth,
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(now))
        };
        if (viewPaused) lines.Add(Strings.AiReadingsWhilePaused);
        AddDiskReadings(lines, resources, primary, secondary);
        AddCpuReading(lines, resources, cpu, temperatureEnabled);
        return string.Join("\n", lines);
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
