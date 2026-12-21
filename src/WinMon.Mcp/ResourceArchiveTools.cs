using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    [McpServerTool(Name = "get_recorder_status", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Read the desktop trend archive's retained bounds, last write, recent observations and one-hour coverage. Recent data does not prove that the desktop process is still running. Does not start recording. No archive path is returned.")]
    public async Task<CallToolResult> GetRecorderStatus(
        [Description("Optional absolute local portable desktop trend archive path.")]
        string? filePath = null, CancellationToken cancellationToken = default)
    {
        if (filePath is not null && !IsLocalDiagnosticPath(filePath)) return Invalid();
        if (!await _trendSlot.WaitAsync(0, cancellationToken)) return Historical("busy");
        try
        {
            var archive = await ReadTrendArchivesAsync(filePath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var buckets = archive.Buckets;
            var now = owner.UtcNow;
            var last = buckets.LastOrDefault();
            var lastObserved = buckets.LastOrDefault(bucket => bucket.Values.Values.Any(value => value.Average.HasValue));
            var hourEnd = new DateTimeOffset(now.UtcTicks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute,
                TimeSpan.Zero);
            var hourStart = hourEnd.AddHours(-1);
            var cpuSeconds = buckets.Where(bucket => bucket.StartUtc >= hourStart && bucket.StartUtc < hourEnd &&
                                                     bucket.Values.TryGetValue(ResourceTrendMetric.Cpu, out var value) &&
                                                     value.Average.HasValue)
                .Sum(bucket => bucket.Values[ResourceTrendMetric.Cpu].ObservedSeconds);
            var ageSeconds = lastObserved is null ? (double?)null :
                Math.Max(0, (now - lastObserved.StartUtc.AddMinutes(1)).TotalSeconds);
            var data = new RecorderStatusResult(buckets.FirstOrDefault()?.StartUtc, last?.StartUtc,
                lastObserved?.StartUtc, archive.Sources.Max(source => source.LastWriteUtc),
                hourStart, hourEnd, Math.Clamp(cpuSeconds / 3600d, 0, 1), ageSeconds,
                ageSeconds is <= 120) { Sources = archive.Sources };
            return Historical(archive.Status(lastObserved is not null), data);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                       JsonException or ArgumentException or OverflowException)
        {
            return Historical("unavailable");
        }
        finally
        {
            _trendSlot.Release();
        }
    }

    [McpServerTool(Name = "get_resource_trend_summary", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Summarize 1–16 resource metrics from one desktop archive snapshot over the same exact UTC-minute-aligned window of 1–168 whole hours. Returns coverage, weighted averages, peaks and target changes, without minute pages. Gaps are unobserved time.")]
    public async Task<CallToolResult> GetResourceTrendSummary(
        [Description("Distinct resource metric names accepted by get_resource_trends; 1–16 entries.")]
        string[] metrics,
        [Description("Inclusive UTC start, aligned to a minute.")]
        DateTimeOffset startUtc,
        [Description("Exclusive UTC end, aligned to a minute; window must be 1–168 whole hours.")]
        DateTimeOffset endUtc,
        [Description("Optional absolute local portable desktop trend archive path.")]
        string? filePath = null, CancellationToken cancellationToken = default)
    {
        var start = startUtc.ToUniversalTime();
        var end = endUtc.ToUniversalTime();
        var hours = (end - start).TotalHours;
        if (!ValidTrendSummaryRequest(metrics, start, end, hours, filePath)) return Invalid();

        if (!await _trendSlot.WaitAsync(0, cancellationToken)) return Historical("busy");
        try
        {
            var archive = await ReadTrendArchivesAsync(filePath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var rows = metrics.Select(metric =>
            {
                var result = ProjectTrendWindow(archive.Buckets, metric, (int)hours, start, end, end, 1);
                return result with { Points = [], NextBeforeUtc = null };
            }).ToArray();
            return Historical(archive.Status(rows.Any(row => row.ObservedSeconds > 0)),
                new ResourceTrendSummaryResult(start, end, rows) { Sources = archive.Sources }, rows.Length);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                       JsonException or ArgumentException or OverflowException)
        {
            return Historical("unavailable");
        }
        finally
        {
            _trendSlot.Release();
        }
    }

    private static bool ValidTrendSummaryRequest(string[] metrics, DateTimeOffset start, DateTimeOffset end,
        double hours, string? filePath)
    {
        return metrics is { Length: >= 1 and <= 16 } &&
               !metrics.Any(metric => metric is null || !TrendMetrics.Contains(metric, StringComparer.OrdinalIgnoreCase)) &&
               metrics.Distinct(StringComparer.OrdinalIgnoreCase).Count() == metrics.Length &&
               start.UtcTicks % TimeSpan.TicksPerMinute == 0 && end.UtcTicks % TimeSpan.TicksPerMinute == 0 &&
               hours is >= 1 and <= 168 && hours == Math.Truncate(hours) &&
               (filePath is null || IsLocalDiagnosticPath(filePath));
    }
}

internal sealed record RecorderStatusResult(
    DateTimeOffset? RetainedFirstMinuteUtc,
    DateTimeOffset? RetainedLastMinuteUtc,
    DateTimeOffset? LastObservedMinuteUtc,
    DateTimeOffset? ArchiveLastWriteUtc,
    DateTimeOffset CoverageSinceUtc,
    DateTimeOffset CoverageUntilUtc,
    double LastHourCpuCoverage,
    double? SecondsSinceLastObservedMinute,
    bool HasRecentObservations)
{
    public TrendArchiveSource[] Sources { get; init; } = [];
}

internal sealed record ResourceTrendSummaryResult(
    DateTimeOffset SinceUtc,
    DateTimeOffset UntilUtc,
    ResourceTrendsResult[] Metrics)
{
    public TrendArchiveSource[] Sources { get; init; } = [];
}
