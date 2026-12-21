using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using MonCore.Monitoring;
using WinMon.Resources;

namespace WinMon.Ai;

internal enum AiChartMetric
{
    CpuHistory, AppCpuTime, AppGpuTime, AppIo, CpuTemperature, GpuTemperature, PrimaryDiskLatency, SecondaryDiskLatency, AppCrashCount,
    PagingReads, CommitUtilization, GpuUtilization, PrimaryDiskActivity, SecondaryDiskActivity
}

internal sealed record AiChartPoint(double Value, DateTimeOffset? Time = null, string? Label = null,
    bool StartsSegment = false);

internal sealed record AiReplyChart(AiChartMetric Metric, string Coverage, AiChartPoint[] Points,
    DateTimeOffset? Start = null, DateTimeOffset? End = null, int BucketMinutes = 0)
{
    internal const int MaxCharts = 3;
    internal const int MaxTimePoints = 120;
    internal const int MaxCategories = 10;

    internal bool IsTemperature => Metric is AiChartMetric.CpuTemperature or AiChartMetric.GpuTemperature;
    internal bool IsDiskLatency => Metric is AiChartMetric.PrimaryDiskLatency or AiChartMetric.SecondaryDiskLatency;
    internal bool IsDiskActivity => Metric is AiChartMetric.PrimaryDiskActivity or AiChartMetric.SecondaryDiskActivity;
    internal bool IsTimeline => Metric is AiChartMetric.CpuHistory or AiChartMetric.PagingReads or
        AiChartMetric.CommitUtilization or AiChartMetric.GpuUtilization || IsTemperature || IsDiskLatency || IsDiskActivity;
    internal string Id => Metric switch
    {
        AiChartMetric.CpuHistory => "cpu-history",
        AiChartMetric.CpuTemperature => "cpu-temperature",
        AiChartMetric.GpuTemperature => "gpu-temperature",
        AiChartMetric.PrimaryDiskLatency => "primary-disk-latency",
        AiChartMetric.SecondaryDiskLatency => "secondary-disk-latency",
        AiChartMetric.AppCrashCount => "app-crashes",
        AiChartMetric.PagingReads => "paging-reads",
        AiChartMetric.CommitUtilization => "memory-commit",
        AiChartMetric.GpuUtilization => "gpu-utilization",
        AiChartMetric.PrimaryDiskActivity => "primary-disk-activity",
        AiChartMetric.SecondaryDiskActivity => "secondary-disk-activity",
        _ => "app-usage"
    };
    [JsonIgnore]
    public string Title => Metric switch
    {
        AiChartMetric.CpuHistory => $"{Strings.History} · {Strings.CPU}",
        AiChartMetric.CpuTemperature => $"{Strings.History} · {Strings.DetailCpuTemperature}",
        AiChartMetric.GpuTemperature => $"{Strings.History} · {Strings.GPU} · {Strings.DetailTemperature}",
        AiChartMetric.PrimaryDiskLatency => $"{Strings.FlightRecorderTrendPrimaryDisk} · {Strings.DetailAverageResponse}",
        AiChartMetric.SecondaryDiskLatency => $"{Strings.FlightRecorderTrendSecondaryDisk} · {Strings.DetailAverageResponse}",
        AiChartMetric.AppCpuTime => $"{Strings.AiAppUsage} · {Strings.UsageCpuTime}",
        AiChartMetric.AppGpuTime => $"{Strings.AiAppUsage} · {Strings.UsageGpuTime}",
        AiChartMetric.AppCrashCount => Strings.AiAppCrashes,
        AiChartMetric.PagingReads => $"{Strings.History} · {Strings.DetailPagingReads}",
        AiChartMetric.CommitUtilization => $"{Strings.History} · {Strings.FlightRecorderTrendCommitUtilization}",
        AiChartMetric.GpuUtilization => $"{Strings.History} · {Strings.AiReadingsGpuEngine}",
        AiChartMetric.PrimaryDiskActivity => $"{Strings.History} · {Strings.FlightRecorderTrendPrimaryDisk}",
        AiChartMetric.SecondaryDiskActivity => $"{Strings.History} · {Strings.FlightRecorderTrendSecondaryDisk}",
        _ => $"{Strings.AiAppUsage} · {Strings.IO}"
    };

    internal bool IsValid() => Enum.IsDefined(Metric) && !string.IsNullOrWhiteSpace(Coverage) &&
        Points is { Length: > 0 } && Points.Length <= (IsTimeline ? MaxTimePoints : MaxCategories) &&
        (!IsTimeline || Start is { } start && End > start && BucketMinutes > 0) &&
        Points.All(point => point is not null && ValidValue(Metric, point.Value) &&
            (IsTimeline ? point.Time is { } time && time >= Start && time <= End : !string.IsNullOrWhiteSpace(point.Label)));

    private static bool ValidValue(AiChartMetric metric, double value) => metric switch
    {
        AiChartMetric.CpuHistory or AiChartMetric.GpuUtilization or AiChartMetric.PrimaryDiskActivity
            or AiChartMetric.SecondaryDiskActivity => value is >= 0 and <= 100,
        AiChartMetric.CpuTemperature or AiChartMetric.GpuTemperature => ThermalHistory.IsTemperature(value),
        AiChartMetric.AppCrashCount => value is >= 1 and <= int.MaxValue && value == Math.Truncate(value),
        _ => double.IsFinite(value) && value >= 0
    };

    internal static AiReplyChart? Timeline(AiChartMetric metric, DateTimeOffset start, DateTimeOffset end, string coverage,
        IEnumerable<AiChartPoint> readings)
    {
        if (end <= start) return null;
        var origin = RollingUsageArchive.CompletedMinuteEnd(start);
        var minutes = Math.Max(1, (int)Math.Floor((end - origin).TotalMinutes) + 1);
        var bucketMinutes = (minutes + MaxTimePoints - 1) / MaxTimePoints;
        var points = new List<AiChartPoint>();
        var previousMinute = DateTimeOffset.MinValue;
        var segment = 0;
        var keptSegment = -1;
        var previousBucket = -1;
        foreach (var reading in readings.OrderBy(point => point.Time))
        {
            if (reading.Time is not { } minute || !ValidValue(metric, reading.Value) || minute < origin || minute > end) continue;
            if (reading.StartsSegment || minute - previousMinute > TimeSpan.FromMinutes(1)) segment++;
            previousMinute = minute;
            var bucket = (int)(minute - origin).TotalMinutes / bucketMinutes;
            var at = minute < start ? start : minute;
            if (bucket != previousBucket)
            {
                points.Add(reading with { Time = at, StartsSegment = segment != keptSegment });
                keptSegment = segment;
                previousBucket = bucket;
            }
            else if (reading.Value > points[^1].Value)
            {
                points[^1] = reading with { Time = at, StartsSegment = points[^1].StartsSegment || segment != keptSegment };
                keptSegment = segment;
            }
        }
        return points.Count == 0 ? null : new(metric, coverage, [.. points], start, end, bucketMinutes);
    }
}

internal static partial class AiChartReply
{
    private const string Prefix = "[[chart:";

    [GeneratedRegex(@"(?:^\s*(?:(?:can|could|would)\s+you\s+)?(?:please\s+)?(?:plot|graph|chart)\b|\b(?:show|include|draw|create|make|give me)\s+(?:(?:me|us)\s+)?(?:(?:a|an|the|as a)\s+)?(?:(?:line|bar)\s+)?(?:chart|plot|graph)\b|\b(?:as|in)\s+(?:a\s+)?(?:(?:line|bar)\s+)?(?:chart|plot|graph)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex ExplicitRequest();

    internal static string Offer(string id, AiReplyChart chart) =>
        $"Available chart: {chart.Title}. To include it, write {Prefix}{id}]] on its own line. " +
        "Use only the offered chart identifiers.";

    internal static (string Text, AiReplyChart[] Charts) Parse(string text,
        IReadOnlyDictionary<string, AiReplyChart> offered, bool explicitRequest = false, bool streaming = false)
    {
        var charts = new List<AiReplyChart>(AiReplyChart.MaxCharts);
        var lines = text.Split('\n');
        var prose = new List<string>(lines.Length);
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line.StartsWith(Prefix, StringComparison.Ordinal))
            {
                if (!streaming && line.EndsWith("]]", StringComparison.Ordinal) && charts.Count < AiReplyChart.MaxCharts &&
                    offered.TryGetValue(line[Prefix.Length..^2], out var chart) && !charts.Contains(chart))
                    charts.Add(chart);
                continue;
            }
            if (streaming && index == lines.Length - 1 && Prefix.StartsWith(line, StringComparison.Ordinal)) continue;
            prose.Add(lines[index]);
        }
        if (!streaming && explicitRequest)
        {
            if (charts.Count == 0 && offered.Count == 1) charts.Add(offered.Values.Single());
            if (offered.Count is > 1 and <= AiReplyChart.MaxCharts && offered.Values.All(chart => chart.IsTimeline) &&
                offered.Values.Select(chart => chart.Metric).Distinct().Count() == offered.Count)
                charts.AddRange(offered.Values.Except(charts));
        }
        return (string.Join('\n', prose), [.. charts]);
    }
}
