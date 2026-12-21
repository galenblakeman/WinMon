namespace MonCore.Monitoring;

/// <summary>A connection observation aligned with one resource sample. It is unavailable when collection did not complete.</summary>
public sealed record ConnectionCapture(
    MonitorSample Sample,
    NetworkConnectionsFrame? Connections,
    IReadOnlyList<ProcessUsage> Owners,
    ProcessNetworkFrame? Network)
{
    public bool Available => Connections?.Available == true;
}

/// <summary>Bounded connection observations for Capture mode, optionally saved with resource history.</summary>
public sealed class ConnectionHistory
{
    // Older captures past the entry budget keep only traffic counters, so period totals still reach back.
    private readonly Queue<ConnectionCapture> _baselines = [];
    private readonly Queue<ConnectionCapture> _captures = [];
    private readonly int _entryBudget;
    private int _entries;

    public ConnectionHistory(int capacity = 600, int entryBudget = 100_000, bool retainProcessSamples = true)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(entryBudget, 1);
        RetainProcessSamples = retainProcessSamples;
        Capacity = capacity;
        _entryBudget = entryBudget;
    }

    public bool RetainProcessSamples { get; }
    public int Capacity { get; private set; }
    public bool WasMemoryLimited { get; private set; }
    public ConnectionCapture? Latest { get; private set; }
    public ConnectionCapture? Oldest =>
        _baselines.TryPeek(out var baseline) ? baseline : _captures.TryPeek(out var capture) ? capture : null;
    /// <remarks>The copy is shared until history next changes, so one refresh does not copy history repeatedly.</remarks>
    public IReadOnlyList<ConnectionCapture> Captures => _snapshot ??= [.. _baselines, .. _captures];

    private ConnectionCapture[]? _snapshot;

    /// <summary>Returns only an exactly aligned capture; callers must not substitute current live readings.</summary>
    public ConnectionCapture? Find(long monotonicTimestamp)
    {
        return monotonicTimestamp <= 0
            ? null
            : _baselines.Concat(_captures).FirstOrDefault(capture =>
                capture.Sample.MonotonicTimestamp == monotonicTimestamp);
    }

    /// <summary>Finds the capture for this retained resource sample, including wall-clock-only test fixtures.</summary>
    public ConnectionCapture? Find(MonitorSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return sample.MonotonicTimestamp > 0
            ? Find(sample.MonotonicTimestamp)
            : _baselines.Concat(_captures).FirstOrDefault(capture => ReferenceEquals(capture.Sample, sample));
    }

    internal void Resize(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        Trim(Latest?.Sample);
    }

    internal void Add(MonitorSample sample, NetworkConnectionsFrame? connections, IReadOnlyList<ProcessUsage> owners,
        ProcessNetworkFrame? network)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(owners);
        var count = EntryCount(connections, owners, network);
        // A huge one-off table is represented as unavailable instead of evicting all useful Capture history.
        if (count > _entryBudget)
        {
            WasMemoryLimited = true;
            connections = null;
            owners = [];
            network = null;
            count = 0;
        }

        // Native monotonic captures resolve by timestamp, so they need no process-frame reference.
        var retained = !RetainProcessSamples && sample.MonotonicTimestamp > 0
            ? sample with { Processes = [] } : sample;
        Latest = new ConnectionCapture(retained, connections, owners, network);
        _captures.Enqueue(Latest);
        _snapshot = null;
        _entries += count;
        Trim(sample);
    }

    private void Trim(MonitorSample? latest)
    {
        if (latest is null) return;
        while (Oldest is { } oldest)
        {
            var age = ProcessRanking.SecondsBetween(oldest.Sample, latest);
            var overBudget = _entries > _entryBudget;
            if (_baselines.Count + _captures.Count <= Capacity && age < Capacity && !overBudget) break;
            WasMemoryLimited |= overBudget;
            _snapshot = null;
            // Within the window, shed the oldest full capture's endpoints and flows before any traffic baseline.
            if (overBudget && age < Capacity && _baselines.Count + _captures.Count <= Capacity &&
                _captures.Count > 1)
            {
                var full = _captures.Dequeue();
                _entries -= EntryCount(full.Connections, full.Owners, full.Network);
                if (full.Network is not { Processes.Count: > 0 } network) continue;
                var baseline = new ConnectionCapture(full.Sample, null, [], network with { Flows = [], Owners = [] });
                _entries += EntryCount(null, [], baseline.Network);
                _baselines.Enqueue(baseline);
                continue;
            }

            var removed = _baselines.Count > 0 ? _baselines.Dequeue() : _captures.Dequeue();
            _entries -= EntryCount(removed.Connections, removed.Owners, removed.Network);
        }
    }

    private static int EntryCount(NetworkConnectionsFrame? connections, IReadOnlyList<ProcessUsage> owners,
        ProcessNetworkFrame? network)
    {
        return checked((connections?.Connections.Count ?? 0) + owners.Count +
                       (network?.Processes.Count ?? 0) + (network?.Flows.Count ?? 0));
    }
}