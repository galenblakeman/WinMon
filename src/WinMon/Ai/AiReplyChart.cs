using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using WinMon.Resources;

namespace WinMon.Ai;

internal enum AiChartMetric { CpuHistory, AppCpuTime, AppGpuTime, AppIo }

internal sealed record AiChartPoint(double Value, DateTimeOffset? Time = null, string? Label = null,
    bool StartsSegment = false);

internal sealed record AiReplyChart(AiChartMetric Metric, string Coverage, AiChartPoint[] Points,
    DateTimeOffset? Start = null, DateTimeOffset? End = null, int BucketMinutes = 0)
{
    internal const int MaxCharts = 2;
    internal const int MaxTimePoints = 120;
    internal const int MaxCategories = 10;

    internal bool IsTimeline => Metric == AiChartMetric.CpuHistory;
    internal string Id => IsTimeline ? "cpu-history" : "app-usage";
    [JsonIgnore]
    public string Title => Metric switch
    {
        AiChartMetric.CpuHistory => $"{Strings.History} · {Strings.CPU}",
        AiChartMetric.AppCpuTime => $"{Strings.AiAppUsage} · {Strings.UsageCpuTime}",
        AiChartMetric.AppGpuTime => $"{Strings.AiAppUsage} · {Strings.UsageGpuTime}",
        _ => $"{Strings.AiAppUsage} · {Strings.IO}"
    };

    internal bool IsValid() => Enum.IsDefined(Metric) && !string.IsNullOrWhiteSpace(Coverage) &&
        Points is { Length: > 0 } && Points.Length <= (IsTimeline ? MaxTimePoints : MaxCategories) &&
        (!IsTimeline || Start is { } start && End > start && BucketMinutes > 0) &&
        Points.All(point => point is not null && double.IsFinite(point.Value) && point.Value >= 0 &&
            (IsTimeline ? point.Value <= 100 && point.Time is { } time && time >= Start && time <= End :
                !string.IsNullOrWhiteSpace(point.Label)));

    internal static AiReplyChart? Cpu(DateTimeOffset start, DateTimeOffset end, string coverage,
        IEnumerable<(DateTimeOffset Minute, double Peak)> readings)
    {
        if (end <= start) return null;
        var origin = MonCore.Monitoring.RollingUsageArchive.CompletedMinuteEnd(start);
        var minutes = Math.Max(1, (int)Math.Floor((end - origin).TotalMinutes) + 1);
        var bucketMinutes = (minutes + MaxTimePoints - 1) / MaxTimePoints;
        var points = new List<AiChartPoint>();
        var previousMinute = DateTimeOffset.MinValue;
        var segment = 0;
        var keptSegment = -1;
        var previousBucket = -1;
        foreach (var (minute, peak) in readings.OrderBy(reading => reading.Minute))
        {
            if (!double.IsFinite(peak) || peak is < 0 or > 100 || minute < origin || minute > end) continue;
            if (minute - previousMinute > TimeSpan.FromMinutes(1)) segment++;
            previousMinute = minute;
            var bucket = (int)(minute - origin).TotalMinutes / bucketMinutes;
            var at = minute < start ? start : minute;
            if (bucket != previousBucket)
            {
                points.Add(new(peak, at, StartsSegment: segment != keptSegment));
                keptSegment = segment;
                previousBucket = bucket;
            }
            else if (peak > points[^1].Value)
            {
                points[^1] = new(peak, at, StartsSegment: points[^1].StartsSegment || segment != keptSegment);
                keptSegment = segment;
            }
        }
        return points.Count == 0 ? null : new(AiChartMetric.CpuHistory, coverage, [.. points], start, end, bucketMinutes);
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
        if (!streaming && explicitRequest && charts.Count == 0 && offered.Count == 1)
            charts.Add(offered.Values.Single());
        return (string.Join('\n', prose), [.. charts]);
    }
}
