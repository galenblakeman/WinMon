using System.Globalization;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal sealed record AiSpikeSelection(DateTimeOffset Center, IReadOnlyList<MonitorSample> Samples,
    CaptureMetric? Metric = null, AiSavedIncidentEvidence? Incident = null);

internal static class AiSlowdown
{
    internal const string AnswerGuidance =
        "Explain the strongest observed evidence for the slowdown and its coverage. Distinguish repeated elevated " +
        "readings from a single peak. Treat paging as context alongside commit use and disk latency. " +
        "A leading process or a nearby event is an observation, not proof of a cause. State when the evidence is inconclusive. " +
        "Use the before, during and after sample counts. Distinguish process-wide I/O from the saved trace of one volume.";

    private sealed record Metric(string Label, string Unit, double? Reference, Func<MonitorSample, double?> Read,
        Func<ProcessUsage, double?>? ReadProcess = null, bool HasByteContributor = false);

    internal static string? Capture(AiSpikeSelection selection)
    {
        var start = selection.Center.AddSeconds(-30);
        var end = selection.Center.AddSeconds(15);
        var data = Capture(selection.Samples, start, end, selection.Center, selection.Metric);
        if (selection is not { Incident: { } evidence, Metric: { } metric }) return data;
        data ??= $"{Strings.AiSlowdown}\n" +
                 Strings.Format(Strings.AiHistoryWindow, AiSkillData.Timestamp(start), AiSkillData.Timestamp(end)) +
                 $"\n{Strings.AiHistoryNoReadings}";
        return data + "\n\n" + evidence.Format(selection.Center, metric);
    }

    internal static string? Capture(IReadOnlyList<MonitorSample> samples, DateTimeOffset start, DateTimeOffset end,
        DateTimeOffset? selected = null, CaptureMetric? selectedMetric = null)
    {
        var window = samples.Where(sample => sample.Timestamp >= start && sample.Timestamp <= end)
            .OrderBy(sample => sample.Timestamp).ToArray();
        var observed = window.Where(sample => !sample.IsGap).ToArray();
        if (observed.Length == 0) return null;
        Metric[] metrics =
        [
            new(Strings.CPU, "%", 85, sample => sample.TotalCpuPercent, process => process.ObservedCpuPercent),
            new(Strings.DetailCommittedLimit, "%", 90, sample => sample.Resources.GetCommitUtilizationPercent(),
                process => process.PrivateBytes, HasByteContributor: true),
            new(Strings.DetailPagingReads, "", null, sample => sample.Resources.PagingReadsPerSecond),
            new($"{Strings.FlightRecorderTrendPrimaryDisk} · {Strings.DetailAverageResponse}", "ms", 50,
                sample => CaptureRules.Value(CaptureMetric.PrimaryDiskLatency, sample)),
            new($"{Strings.FlightRecorderTrendSecondaryDisk} · {Strings.DetailAverageResponse}", "ms", 50,
                sample => CaptureRules.Value(CaptureMetric.SecondaryDiskLatency, sample)),
            new(Strings.AiReadingsGpuEngine, "%", 95, sample => sample.Resources.GpuPercent)
        ];
        var lines = new List<string>
        {
            Strings.AiSlowdown,
            Strings.Format(Strings.AiHistoryWindow, AiSkillData.Timestamp(start), AiSkillData.Timestamp(end)),
            Strings.Format(Strings.AiHistoryCoverage, AiSkillData.Timestamp(observed[0].Timestamp),
                AiSkillData.Timestamp(observed[^1].Timestamp), observed.Length, window.Length - observed.Length)
        };
        if (selected is { } center)
            AddSelection(lines, observed, center, selectedMetric);

        foreach (var metric in metrics)
            AddMetricSummary(lines, observed, metric);
        return string.Join("\n", lines);
    }

    private static void AddSelection(List<string> lines, MonitorSample[] observed, DateTimeOffset center,
        CaptureMetric? selectedMetric)
    {
        lines.Add(Strings.Format(Strings.AiSlowdownSelectedTime, AiSkillData.Timestamp(center)));
        if (selectedMetric is not { } chosen) return;
        var selection = observed.LastOrDefault(sample => sample.Timestamp == center);
        var value = selection is null ? null : CaptureRules.Value(chosen, selection);
        lines.Add($"{CaptureReportText.MetricName(chosen, new ResourceSample())} · " +
                  (value is { } reading ? CaptureReportText.Value(chosen, reading) : Strings.Unavailable));
        if (selection is { ResourceOnly: false })
            AddSelectedProcesses(lines, selection, chosen);
    }

    private static void AddMetricSummary(List<string> lines, MonitorSample[] observed, Metric metric)
    {
        var readings = observed.Select(sample => (Sample: sample, Value: metric.Read(sample)))
            .Where(row => row.Value is >= 0 and < double.PositiveInfinity).ToArray();
        if (readings.Length == 0)
        {
            lines.Add($"{metric.Label} · {Strings.Unavailable}");
            return;
        }
        var peak = readings.MaxBy(row => row.Value);
        var average = readings.Average(row => row.Value)!.Value;
        lines.Add($"{metric.Label} · {Strings.Format(Strings.AiHistoryMetric, Value(average, metric.Unit),
            Value(peak.Value!.Value, metric.Unit))} ({AiSkillData.Timestamp(peak.Sample.Timestamp)})");
        if (metric.Reference is { } reference)
        {
            lines.Add(Strings.Format(Strings.AiSlowdownElevated, readings.Count(row => row.Value >= reference),
                readings.Length, Value(reference, metric.Unit)));
        }
        if (metric.ReadProcess is { } readProcess && peak.Value >= metric.Reference && !peak.Sample.ResourceOnly)
            AddPeakContributor(lines, peak.Sample, metric, readProcess);
    }

    private static void AddPeakContributor(List<string> lines, MonitorSample sample, Metric metric,
        Func<ProcessUsage, double?> readProcess)
    {
        var leader = sample.Processes.Select(process => (Process: process, Value: readProcess(process)))
            .Where(row => row.Value is > 0 and < double.PositiveInfinity).DefaultIfEmpty().MaxBy(row => row.Value);
        if (leader.Process is not { } process || leader.Value is not { } value) return;
        var name = string.IsNullOrWhiteSpace(process.AppName) ? process.Name : process.AppName;
        lines.Add(Strings.Format(Strings.AiSlowdownContributor, AiSkillData.PublicName(name),
            metric.HasByteContributor ? UsageText.Bytes(value) : Value(value, metric.Unit)));
    }

    private static string Value(double value, string unit) =>
        $"{value.ToString("0.0", CultureInfo.InvariantCulture)} {unit}".TrimEnd();

    private static void AddSelectedProcesses(List<string> lines, MonitorSample sample, CaptureMetric metric)
    {
        var label = metric switch
        {
            CaptureMetric.Cpu => Strings.CPU,
            CaptureMetric.Memory => Strings.ResidentMemory,
            CaptureMetric.Gpu => Strings.GPU,
            CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk or CaptureMetric.PrimaryDiskLatency
                or CaptureMetric.SecondaryDiskLatency => Strings.ReadWriteIO,
            _ => null
        };
        if (label is null) return;
        var processes = IncidentTimeline.ProcessReadings(sample, metric)
            .Where(row => row.Value is > 0 and < double.PositiveInfinity).Take(3).ToArray();
        if (processes.Length == 0) return;
        lines.Add($"{Strings.ProcessesTab} · {Strings.Format(Strings.RankedByMetric, label)}");
        foreach (var row in processes)
        {
            var process = row.Process;
            var name = string.IsNullOrWhiteSpace(process.AppName) ? process.Name : process.AppName;
            var value = row.Value.GetValueOrDefault();
            lines.Add($"{AiSkillData.PublicName(name)} · {SelectedProcessValue(metric, value)}");
        }
    }

    private static string SelectedProcessValue(CaptureMetric metric, double value) => metric switch
    {
        CaptureMetric.Cpu or CaptureMetric.Gpu => Value(value, "%"),
        CaptureMetric.Memory => UsageText.Bytes(value),
        _ => UsageText.Bytes(value) + "/s"
    };
}
