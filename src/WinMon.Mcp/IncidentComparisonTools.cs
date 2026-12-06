using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    [McpServerTool(Name = "compare_incident_bundles", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Compare the same resource metric in two explicitly supplied local .wmincident files. Returns observed averages, peaks and adjacent ten-second windows around each saved selection. Missing readings stay unavailable. Does not compare process identities across machines or expose paths, names or endpoints.")]
    public async Task<CallToolResult> CompareIncidentBundles(
        [Description("Absolute local path of the first saved .wmincident file.")] string firstPath,
        [Description("Absolute local path of the second saved .wmincident file.")] string secondPath,
        [Description("Optional common system resource metric. Required when the files selected different metrics.")]
        string? metric = null, CancellationToken cancellationToken = default)
    {
        if (!IsIncidentPath(firstPath) || !IsIncidentPath(secondPath) ||
            string.Equals(firstPath, secondPath, StringComparison.OrdinalIgnoreCase) ||
            (metric is not null && (!Enum.TryParse(metric, true, out CaptureMetric parsed) ||
                                    !HistoricalResourceMetrics.Contains(parsed)))) return Invalid();

        return await RunIncidentRead(token =>
        {
            var first = IncidentRecording.Load(firstPath);
            token.ThrowIfCancellationRequested();
            var second = IncidentRecording.Load(secondPath);
            token.ThrowIfCancellationRequested();
            if (first.Observations.Length == 0 || second.Observations.Length == 0)
                return Historical("notObserved");
            if (metric is null && first.Metric != second.Metric) return Invalid();
            var selected = metric is null ? first.Metric : Enum.Parse<CaptureMetric>(metric, true);
            var left = SummarizeIncident(first, selected);
            var right = SummarizeIncident(second, selected);
            return Historical(left.ObservedCount > 0 && right.ObservedCount > 0 ? "ok" : "notObserved",
                new IncidentComparisonResult(selected.ToString(), left, right,
                    left.Average is { } a && right.Average is { } b ? b - a : null,
                    left.Peak is { } x && right.Peak is { } y ? y - x : null));
        }, cancellationToken);
    }

    private static IncidentComparisonSide SummarizeIncident(IncidentRecording recording, CaptureMetric metric)
    {
        var samples = recording.Observations.Select(row => row.Sample).ToArray();
        var readings = samples.Where(sample => !sample.IsGap)
            .Select(sample => (Sample: sample, Value: CaptureRules.Value(metric, sample)))
            .Where(row => row.Value is { } value && double.IsFinite(value)).ToArray();
        var selected = samples[recording.SelectedIndex];
        var windows = IncidentTimeline.Compare(samples, selected, metric);
        var peak = readings.OrderByDescending(row => row.Value).FirstOrDefault();
        return new IncidentComparisonSide(selected.Timestamp.ToUniversalTime(), samples.Length,
            samples.Count(sample => sample.IsGap), readings.Length,
            readings.Length == 0 ? null : readings.Average(row => row.Value!.Value),
            peak.Value, peak.Value.HasValue ? peak.Sample.Timestamp.ToUniversalTime() : null,
            windows.Before, windows.During, windows.After);
    }
}

internal sealed record IncidentComparisonSide(DateTimeOffset SelectedUtc, int TotalObservations, int GapCount,
    int ObservedCount, double? Average, double? Peak, DateTimeOffset? PeakUtc,
    IncidentTimeline.Reading Before, IncidentTimeline.Reading During, IncidentTimeline.Reading After);

internal sealed record IncidentComparisonResult(string Metric, IncidentComparisonSide First,
    IncidentComparisonSide Second, double? AverageChange, double? PeakChange);
