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
    [Description("Opt-in recording of at most 60 seconds of current resource and process observations to a new local .wmincident file. An optional threshold must hold for the requested consecutive valid seconds; if it does not, no file is written. Requires an explicit output path, never overwrites, and does not enable desktop capture rules. The saved bundle may contain process names and paths; the response omits them.")]
    public async Task<CallToolResult> RecordIncident(
        [Description("Explicit absolute local path for a new .wmincident file. Parent folder must exist.")]
        string filePath,
        [Description("System resource metric, such as Cpu, Memory, PrimaryDisk, Gpu or PrimaryDiskLatency.")]
        string metric = "Cpu",
        [Description("Recording duration in seconds, 1–60.")]
        int durationSeconds = 30,
        [Description("Optional trigger threshold in the metric's native units. If omitted, save the observed peak.")]
        double? threshold = null,
        [Description("Consecutive valid seconds at or above threshold, 1–60 and no greater than duration.")]
        int holdSeconds = 1,
        CancellationToken cancellationToken = default)
    {
        if (!ValidIncidentRequest(filePath, metric, durationSeconds, threshold, holdSeconds, out var selected))
            return Invalid();
        if (!await _incidentCaptureSlot.WaitAsync(0, cancellationToken)) return Historical("busy");
        try
        {
            var directory = Path.GetDirectoryName(filePath)!;
            if (!Directory.Exists(directory) ||
                (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 || File.Exists(filePath))
                return Historical("unavailable");

            await using var request = await owner.AcquireAsync(cancellationToken);
            var initial = await owner.CurrentAsync(cancellationToken);
            if (initial is null || !owner.IsFresh(initial))
                return Responses.Result(Responses.Envelope(owner, initial, null));
            var collected = await CollectIncidentSamplesAsync(initial.Sequence, selected, durationSeconds, threshold,
                holdSeconds, cancellationToken);
            if (collected is null) return Historical("incomplete");
            cancellationToken.ThrowIfCancellationRequested();
            var (samples, fired) = collected.Value;
            if (samples.Count == 0 || (threshold.HasValue && fired is null)) return Historical("notObserved");
            var peak = fired?.Fired ?? IncidentTimeline.Peak(samples, selected);
            if (peak is null) return Historical("notObserved");
            var selectedIndex = samples.FindIndex(sample => ReferenceEquals(sample, peak));
            if (selectedIndex < 0) return Historical("unavailable");
            return SaveRecordedIncident(filePath, selected, threshold, holdSeconds, samples, fired, selectedIndex);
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
        int holdSeconds, out CaptureMetric selected)
    {
        selected = default;
        return IsIncidentPath(filePath) && metric is not null &&
               Enum.GetNames<CaptureMetric>().Contains(metric, StringComparer.OrdinalIgnoreCase) &&
               Enum.TryParse(metric, true, out selected) && HistoricalResourceMetrics.Contains(selected) &&
               durationSeconds is >= 1 and <= 60 && holdSeconds is >= 1 and <= 60 &&
               holdSeconds <= durationSeconds && (threshold is not null || holdSeconds == 1) &&
               (threshold is not { } value || (double.IsFinite(value) && ValidCaptureThreshold(selected, value)));
    }

    private async Task<(List<MonitorSample> Samples, CaptureFired? Fired)?> CollectIncidentSamplesAsync(long sequence,
        CaptureMetric selected, int durationSeconds, double? threshold, int holdSeconds, CancellationToken cancellationToken)
    {
        var samples = new List<MonitorSample>();
        var rules = threshold is { } trigger
            ? new CaptureRules([new CaptureRuleSetting(selected, true, trigger, holdSeconds)],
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
                    samples.Add(sample);
                    if (fired is null) fired = rules?.Observe(sample).FirstOrDefault();
                    if (owner.Seconds(start, frame.ObservedAt) < durationSeconds) continue;
                    complete = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        return (samples, fired);
    }

    private CallToolResult SaveRecordedIncident(string filePath, CaptureMetric selected, double? threshold,
        int holdSeconds, List<MonitorSample> samples, CaptureFired? fired, int selectedIndex)
    {
        MonitorSample? previous = null;
        var observations = samples.Select(sample =>
        {
            var changes = IncidentTimeline.Changes(previous, sample);
            previous = sample;
            return new IncidentObservation(sample, null, [], changes?.Started, changes?.Stopped);
        }).ToArray();
        var incident = new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            observations, selected, selectedIndex)
        {
            Trigger = fired is null ? null : new IncidentTrigger(selected, threshold!.Value, holdSeconds,
                fired.Run[^1], "", null, null)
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
