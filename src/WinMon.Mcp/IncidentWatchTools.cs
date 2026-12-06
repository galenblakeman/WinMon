using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private readonly object _watchGate = new();
    private CancellationTokenSource? _watchCancellation;
    private Task? _watchTask;
    private IncidentWatchState _watchState = new("idle", 0, null, null);

    [McpServerTool(Name = "start_incident_watch", ReadOnly = false, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Start one bounded background incident watcher for this MCP server session. It observes one threshold for up to 3600 seconds, saves up to 20 new .wmincident files in an explicit local folder, and stops when the session ends. Captures contain process names and paths. It never overwrites or deletes files.")]
    public Task<CallToolResult> StartIncidentWatch(
        [Description("Existing absolute local output folder.")] string folder,
        [Description("Capture metric, including targeted application and service metrics.")] string metric,
        [Description("Threshold in the metric's native units.")] double threshold,
        [Description("Consecutive valid seconds required to fire, 1–300.")] int holdSeconds = 10,
        [Description("Maximum watch duration in seconds, 1–3600.")] int maximumSeconds = 3600,
        [Description("Stop after this many saved incidents, 1–20.")] int maxCaptures = 20,
        [Description("Exact executable name, executable path or service name for a targeted metric.")]
        string? target = null)
    {
        if (maxCaptures is < 1 or > 20 || !IsLocalDiagnosticPath(folder) ||
            !ValidIncidentRequest(Path.Combine(folder, "probe.wmincident"), metric, maximumSeconds, threshold,
                holdSeconds, target, out var selected)) return Task.FromResult(Invalid());
        try
        {
            if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                return Task.FromResult(Historical("unavailable"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Task.FromResult(Historical("unavailable"));
        }

        lock (_watchGate)
        {
            if (_watchTask is { IsCompleted: false }) return Task.FromResult(Historical("busy", _watchState));
            _watchCancellation?.Dispose();
            _watchCancellation = new CancellationTokenSource();
            _watchState = new IncidentWatchState("running", 0, null, owner.UtcNow);
            var cancellation = _watchCancellation;
            _watchTask = Task.Run(() => WatchIncidentsAsync(folder, selected, threshold, holdSeconds,
                maximumSeconds, maxCaptures, target?.Trim() ?? "", cancellation.Token));
            return Task.FromResult(Historical("ok", _watchState));
        }
    }

    [McpServerTool(Name = "get_incident_watch_status", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Read this MCP server session's background incident watcher state and the last saved filename. Does not read or change incident files.")]
    public CallToolResult GetIncidentWatchStatus()
    {
        lock (_watchGate) return Historical("ok", _watchState);
    }

    [McpServerTool(Name = "stop_incident_watch", ReadOnly = false, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Stop this MCP server session's background incident watcher. A capture still awaiting its post-trigger observations is not saved.")]
    public async Task<CallToolResult> StopIncidentWatch()
    {
        Task? task;
        lock (_watchGate)
        {
            _watchCancellation?.Cancel();
            task = _watchTask;
        }
        if (task is not null) await task.ConfigureAwait(false);
        lock (_watchGate) return Historical("ok", _watchState);
    }

    public async ValueTask DisposeAsync()
    {
        Task? task;
        lock (_watchGate)
        {
            _watchCancellation?.Cancel();
            task = _watchTask;
        }
        if (task is not null) await task.ConfigureAwait(false);
        _watchCancellation?.Dispose();
    }

    private async Task WatchIncidentsAsync(string folder, CaptureMetric metric, double threshold, int holdSeconds,
        int maximumSeconds, int maxCaptures, string target, CancellationToken stop)
    {
        var rule = new CaptureRuleSetting(metric, true, threshold, holdSeconds) { Target = target };
        var rules = new CaptureRules([rule], TimeSpan.FromSeconds(16), Environment.ProcessorCount);
        var frames = new Queue<PublishedFrame>();
        CaptureFired? fired = null;
        try
        {
            if (metric is CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork) owner.EnableTraffic();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(maximumSeconds), owner.Clock);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop, deadline.Token);
            await using var lease = await owner.AcquireAsync(linked.Token).ConfigureAwait(false);
            var current = await owner.CurrentAsync(linked.Token).ConfigureAwait(false);
            if (current is null || !owner.IsFresh(current)) throw new InvalidOperationException("No fresh sample.");
            var sequence = current.Sequence;
            while (true)
            {
                await owner.WaitForChangeAsync(sequence, linked.Token).ConfigureAwait(false);
                foreach (var frame in owner.ReadAfter(sequence))
                {
                    sequence = frame.Sequence;
                    var sample = frame.Frame.Full;
                    frames.Enqueue(frame);
                    fired ??= rules.Observe(sample, frame.Frame.Services, frame.Network).FirstOrDefault();
                    if (fired is null)
                    {
                        while (frames.Count > 31) frames.Dequeue();
                        continue;
                    }
                    if ((sample.Timestamp - fired.Fired.Timestamp).TotalSeconds < 15) continue;
                    SaveWatchedIncident(folder, metric, threshold, holdSeconds, frames, fired);
                    fired = null;
                    frames.Clear();
                    lock (_watchGate)
                    {
                        if (_watchState.SavedCount >= maxCaptures)
                        {
                            _watchState = _watchState with { Status = "completed" };
                            return;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            lock (_watchGate) _watchState = _watchState with { Status = "stopped" };
        }
        catch (OperationCanceledException)
        {
            lock (_watchGate) _watchState = _watchState with { Status = "completed" };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                   ArgumentException or InvalidOperationException or OverflowException)
        {
            lock (_watchGate) _watchState = _watchState with { Status = "unavailable" };
        }
    }

    private void SaveWatchedIncident(string folder, CaptureMetric metric, double threshold, int holdSeconds,
        Queue<PublishedFrame> frames, CaptureFired fired)
    {
        var fileName = $"WinMon-Mcp-{owner.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.wmincident";
        var samples = frames.ToList();
        var selected = samples.FindIndex(frame => ReferenceEquals(frame.Frame.Full, fired.Fired));
        if (selected < 0) throw new InvalidDataException("Missing fired observation.");
        SaveRecordedIncident(Path.Combine(folder, fileName), ResourceMetric(metric), threshold, holdSeconds,
            samples, fired, selected);
        lock (_watchGate)
            _watchState = _watchState with { SavedCount = _watchState.SavedCount + 1, LastFileName = fileName };
    }
}

internal sealed record IncidentWatchState(string Status, int SavedCount, string? LastFileName,
    DateTimeOffset? StartedUtc);
