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
        if (!_approveSensitive("compare_incident_bundles")) return ApprovalRequired();

        return await RunIncidentRead(token =>
        {
            var first = IncidentRecording.Load(firstPath, token);
            var second = IncidentRecording.Load(secondPath, token);
            token.ThrowIfCancellationRequested();
            if (first.Observations.Length == 0 || second.Observations.Length == 0)
                return Historical("notObserved");
            if (metric is null && first.Metric != second.Metric) return Invalid();
            var selected = metric is null ? first.Metric : Enum.Parse<CaptureMetric>(metric, true);
            var left = IncidentTimeline.SummarizeResource(first, selected);
            var right = IncidentTimeline.SummarizeResource(second, selected);
            return Historical(left.ObservedCount > 0 && right.ObservedCount > 0 ? "ok" : "notObserved",
                new IncidentComparisonResult(selected.ToString(), left, right,
                    left.Average is { } a && right.Average is { } b ? b - a : null,
                    left.Peak is { } x && right.Peak is { } y ? y - x : null));
        }, cancellationToken);
    }
}

internal sealed record IncidentComparisonResult(string Metric, IncidentTimeline.ResourceSummary First,
    IncidentTimeline.ResourceSummary Second, double? AverageChange, double? PeakChange);
