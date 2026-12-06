using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private readonly SemaphoreSlim _incidentCaptureSlot = new(1, 1);

    [McpServerTool(Name = "record_incident", ReadOnly = false, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Opt-in recording to a new local .wmincident file. Untriggered capture lasts at most 300 seconds. A triggered request can wait up to 3600 seconds for one resource, process, application or service threshold, then records a short follow-up. Requires an explicit output path, never overwrites, and does not enable desktop capture rules. The saved bundle may contain process names and paths; the response omits them.")]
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
        if (!await _incidentCaptureSlot.WaitAsync(0, cancellationToken)) return Historical("busy");
        try
        {
            var directory = Path.GetDirectoryName(filePath)!;
            if (!Directory.Exists(directory) ||
                (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 || File.Exists(filePath))
                return Historical("unavailable");

            if (selected is CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork) owner.EnableTraffic();
            await using var request = await owner.AcquireAsync(cancellationToken);
            var initial = await owner.CurrentAsync(cancellationToken);
            if (initial is null || !owner.IsFresh(initial))
                return Responses.Result(Responses.Envelope(owner, initial, null));
            var collected = await CollectIncidentSamplesAsync(initial.Sequence, selected, durationSeconds, threshold,
                holdSeconds, target?.Trim() ?? "", cancellationToken);
            if (collected is null) return Historical("incomplete");
            cancellationToken.ThrowIfCancellationRequested();
            var (frames, fired) = collected.Value;
            if (frames.Count == 0 || (threshold.HasValue && fired is null)) return Historical("notObserved");
            var samples = frames.Select(frame => frame.Frame.Full).ToArray();
            var resourceMetric = ResourceMetric(selected);
            var peak = fired?.Fired ?? IncidentTimeline.Peak(samples, resourceMetric);
            if (peak is null) return Historical("notObserved");
            var selectedIndex = Array.FindIndex(samples, sample => ReferenceEquals(sample, peak));
            if (selectedIndex < 0) return Historical("unavailable");
            return SaveRecordedIncident(filePath, resourceMetric, threshold, holdSeconds, frames, fired,
                selectedIndex);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                       ArgumentException or OverflowException)
        {
            return Historical("unavailable");
        }
        finally
        {
            _incidentCaptureSlot.Release();
        }
    }

    private static bool ValidIncidentRequest(string filePath, string metric, int durationSeconds, double? threshold,
        int holdSeconds, string? target, out CaptureMetric selected)
    {
        selected = default;
        return IsIncidentPath(filePath) && metric is not null &&
               Enum.GetNames<CaptureMetric>().Contains(metric, StringComparer.OrdinalIgnoreCase) &&
               Enum.TryParse(metric, true, out selected) && HistoricalResourceMetrics.Contains(ResourceMetric(selected)) &&
               durationSeconds >= 1 && durationSeconds <= (threshold.HasValue ? 3600 : 300) &&
               holdSeconds is >= 1 and <= 300 && holdSeconds <= durationSeconds &&
               (threshold is not null || (holdSeconds == 1 && selected == ResourceMetric(selected))) &&
               (new CaptureRuleSetting(selected, true, threshold ?? 0, holdSeconds).IsTargeted
                   ? threshold.HasValue && target is { Length: > 0 and <= 512 } && target.Trim().Length > 0
                   : string.IsNullOrEmpty(target)) &&
               (threshold is not { } value || (double.IsFinite(value) && ValidCaptureThreshold(selected, value)));
    }

    private static CaptureMetric ResourceMetric(CaptureMetric metric) => metric switch
    {
        CaptureMetric.Process or CaptureMetric.ApplicationCpu or CaptureMetric.ServiceCpu => CaptureMetric.Cpu,
        CaptureMetric.ApplicationMemory or CaptureMetric.ServiceMemory => CaptureMetric.Memory,
        CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork => CaptureMetric.Network,
        _ => metric
    };

    private async Task<(List<PublishedFrame> Frames, CaptureFired? Fired)?> CollectIncidentSamplesAsync(long sequence,
        CaptureMetric selected, int durationSeconds, double? threshold, int holdSeconds, string target,
        CancellationToken cancellationToken)
    {
        var frames = new List<PublishedFrame>();
        var rules = threshold is { } trigger
            ? new CaptureRules([new CaptureRuleSetting(selected, true, trigger, holdSeconds) { Target = target }],
                TimeSpan.Zero, Environment.ProcessorCount)
            : null;
        CaptureFired? fired = null;
        var start = owner.Now;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(durationSeconds + 2), owner.Clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        var complete = false;
        try
        {
            while (!complete)
            {
                await owner.WaitForChangeAsync(sequence, linked.Token);
                foreach (var frame in owner.ReadAfter(sequence))
                {
                    sequence = frame.Sequence;
                    var sample = frame.Frame.Full;
                    frames.Add(frame);
                    if (fired is null) fired = rules?.Observe(sample, frame.Frame.Services, frame.Network).FirstOrDefault();
                    if (threshold.HasValue && fired is null && frames.Count > 31) frames.RemoveAt(0);
                    if (fired is { } hit &&
                        (sample.Timestamp - hit.Fired.Timestamp).TotalSeconds >= 15) complete = true;
                    if (!complete && owner.Seconds(start, frame.ObservedAt) < durationSeconds) continue;
                    complete = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        return (frames, fired);
    }

    private CallToolResult SaveRecordedIncident(string filePath, CaptureMetric selected, double? threshold,
        int holdSeconds, IReadOnlyList<PublishedFrame> frames, CaptureFired? fired, int selectedIndex)
    {
        MonitorSample? previous = null;
        var observations = frames.Select(frame =>
        {
            var sample = frame.Frame.Full;
            var changes = IncidentTimeline.Changes(previous, sample);
            previous = sample;
            var network = frame.Network is { AllProcesses: false } captured
                ? captured with { Flows = [], CurrentFlows = null }
                : null;
            return new IncidentObservation(sample, network, network?.Owners ?? [], changes?.Started, changes?.Stopped);
        }).ToArray();
        var incident = new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            observations, selected, selectedIndex)
        {
            Trigger = fired is null ? null : new IncidentTrigger(fired.Rule.Metric, threshold!.Value, holdSeconds,
                fired.Run[^1], fired.Rule.Target, fired.Process?.Identity, fired.Process?.Name)
        };
        incident.Save(filePath, false);
        return Historical("ok", new RecordedIncidentResult(Path.GetFileName(filePath), selected.ToString(),
            observations.First().Sample.Timestamp.ToUniversalTime(),
            observations.Last().Sample.Timestamp.ToUniversalTime(), observations.Length,
            observations[selectedIndex].Sample.Timestamp.ToUniversalTime(), fired is not null));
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
