using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private readonly SemaphoreSlim _incidentCaptureSlot = new(1, 1);

    [McpServerTool(Name = "record_incident", ReadOnly = false, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Opt-in recording to a new local .wmincident file. Untriggered capture lasts at most 300 seconds. A triggered request can wait up to 3600 seconds for one resource, process, application or service threshold, then records a short follow-up. Requires an explicit output path, never overwrites, and does not enable desktop capture rules. Windows events are not collected; use get_system_events or list_crashes for the same period. The saved bundle may contain process names and paths; the response omits them.")]
    public async Task<CallToolResult> RecordIncident(
        [Description("Explicit absolute local path for a new .wmincident file. Parent folder must exist.")]
        string filePath,
        [Description("Capture metric, such as Cpu, Process, ApplicationCpu or ServiceMemory.")]
        string metric = "Cpu",
        [Description("Untriggered duration, 1–300 seconds; triggered wait deadline, 1–3600 seconds.")]
        int durationSeconds = 30,
        [Description("Optional trigger threshold in the metric's native units. If omitted, save the observed peak.")]
        double? threshold = null,
        [Description("Consecutive valid seconds at or above threshold, 1–300 and no greater than duration.")]
        int holdSeconds = 1,
        [Description("Exact executable name, executable path or service name for an application/service metric.")]
        string? target = null,
        CancellationToken cancellationToken = default)
    {
        if (!ValidIncidentRequest(filePath, metric, durationSeconds, threshold, holdSeconds, target,
                out var selected))
            return Invalid();
        if (!_approveSensitive("record_incident")) return ApprovalRequired();
        using var slotLease = await TryEnterAsync(_incidentCaptureSlot, cancellationToken, TimeSpan.Zero);
        if (slotLease is null) return Busy(30); // A recording can hold the slot for up to an hour.
        try
        {
            var directory = Path.GetDirectoryName(filePath)!;
            if (!Directory.Exists(directory)) return Historical("unavailable", error: "folderNotFound");
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                return Historical("unavailable", error: "folderIsLink");
            if (File.Exists(filePath)) return Historical("fileExists", error: "fileExists");

            await using var request = await owner.AcquireAsync(cancellationToken);
            if (selected is CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork) owner.EnableTraffic();
            var initial = await owner.CurrentAsync(cancellationToken);
            if (initial is null || !owner.IsFresh(initial))
                return Responses.Result(Responses.Envelope(owner, initial, null));
            var rule = new CaptureRuleSetting(selected, true, threshold ?? 0, holdSeconds)
                { Target = target?.Trim() ?? "" };
            var collector = await CollectIncidentAsync(initial.Sequence, rule, threshold.HasValue, durationSeconds,
                cancellationToken);
            if (collector is null) return Historical("incomplete");
            cancellationToken.ThrowIfCancellationRequested();
            // Save nothing unless the threshold fired or an untriggered capture saw a valid peak.
            var incident = collector.CreateRecording();
            if (incident is null || (incident.Trigger is null &&
                                     IncidentTimeline.Peak([.. incident.Observations.Select(item => item.Sample)],
                                         incident.Metric) is null))
                return Historical("notObserved");
            return SaveRecordedIncident(filePath, incident);
        }
        catch (IOException) when (File.Exists(filePath)) // Another program created it during the recording.
        {
            return Historical("fileExists", error: "fileExists");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                       ArgumentException or OverflowException)
        {
            return Historical("unavailable");
        }
    }

    private static bool ValidIncidentRequest(string filePath, string metric, int durationSeconds, double? threshold,
        int holdSeconds, string? target, out CaptureMetric selected)
    {
        selected = default;
        return IsIncidentPath(filePath) && metric is not null &&
               Enum.GetNames<CaptureMetric>().Contains(metric, StringComparer.OrdinalIgnoreCase) &&
               Enum.TryParse(metric, true, out selected) &&
               HistoricalResourceMetrics.Contains(IncidentCollector.ResourceMetric(selected)) &&
               durationSeconds >= 1 && durationSeconds <= (threshold.HasValue ? 3600 : 300) &&
               holdSeconds is >= 1 and <= 300 && holdSeconds <= durationSeconds &&
               (threshold is not null ||
                (holdSeconds == 1 && selected == IncidentCollector.ResourceMetric(selected))) &&
               (new CaptureRuleSetting(selected, true, threshold ?? 0, holdSeconds).IsTargeted
                   ? threshold.HasValue && target is { Length: > 0 and <= 512 } && target.Trim().Length > 0
                   : string.IsNullOrEmpty(target)) &&
               (threshold is not { } value || (double.IsFinite(value) && ValidCaptureThreshold(selected, value)));
    }

    private async Task<IncidentCollector?> CollectIncidentAsync(long sequence, CaptureRuleSetting rule,
        bool triggered, int durationSeconds, CancellationToken cancellationToken)
    {
        var collector = new IncidentCollector(rule, triggered, durationSeconds);
        var start = owner.Now;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(durationSeconds + 2), owner.Clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            await foreach (var frame in owner.ReadFramesAsync(sequence, linked.Token))
                if (collector.Observe(frame.Frame.Full, frame.Frame.Full, frame.Frame.Services, frame.Network) ||
                    owner.Seconds(start, frame.ObservedAt) >= durationSeconds)
                    return collector;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }

        return null;
    }

    private CallToolResult SaveRecordedIncident(string filePath, IncidentRecording incident)
    {
        incident.Save(filePath, false);
        var observations = incident.Observations;
        return Historical("ok", new RecordedIncidentResult(Path.GetFileName(filePath), incident.Metric.ToString(),
            observations[0].Sample.Timestamp.ToUniversalTime(), observations[^1].Sample.Timestamp.ToUniversalTime(),
            observations.Length, observations[incident.SelectedIndex].Sample.Timestamp.ToUniversalTime(),
            incident.Trigger is not null));
    }

    private static bool ValidCaptureThreshold(CaptureMetric metric, double value)
    {
        var rule = new CaptureRuleSetting(metric, true, value, 1);
        return rule.Normalized().Threshold == value;
    }
}

internal sealed record RecordedIncidentResult(
    string FileName,
    string Metric,
    DateTimeOffset StartedUtc,
    DateTimeOffset EndedUtc,
    int ObservationCount,
    DateTimeOffset SelectedUtc,
    bool ThresholdTriggered);
