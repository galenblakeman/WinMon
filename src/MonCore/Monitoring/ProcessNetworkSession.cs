// Deserialized payloads can contain null despite non-nullable model annotations.
// ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>Client-session process-network totals adjusted from service-generation counters.</summary>
public sealed record ProcessNetworkFrame(
    long TimestampQpc,
    long Frequency,
    ProcessNetworkQuality Quality,
    IReadOnlyList<ProcessNetworkReading> Processes)
{
    /// <summary>Source-owned session identity; counters cannot be differenced across sessions.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid ObservationSessionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ProcessNetworkIncompleteReason IncompleteReasons { get; init; }

    /// <summary>Identifies the client counter session. Empty denotes a frame recorded without a session ID.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid CounterSessionId { get; init; }

    /// <summary>Host-wide readings are held in memory and excluded from automatic disk history.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllProcesses { get; init; }

    /// <summary>Observed endpoint-pair traffic; consult <see cref="FlowTrafficSupported"/> to distinguish unsupported from empty.</summary>
    public IReadOnlyList<ProcessNetworkFlowReading> Flows { get; init; } = [];

    /// <summary>Event-time bounds for the delayed rate window represented by this frame.</summary>
    public long WindowStartQpc { get; init; }

    public long WindowEndQpc { get; init; }

    /// <summary>Latest portable process metadata for current or retained network lifetimes.</summary>
    public IReadOnlyList<ProcessUsage> Owners { get; init; } = [];

    /// <summary>Wire lifetimes that are current; retained-only lifetimes keep totals but have no live rate.</summary>
    public IReadOnlySet<ProcessLifetimeIdentity>? CurrentLifetimes { get; init; }

    /// <summary>Flow identities that were present in the current service snapshot.</summary>
    public IReadOnlySet<ProcessNetworkFlowIdentity>? CurrentFlows { get; init; }

    /// <summary>Whether the connected service can provide endpoint-pair traffic.</summary>
    public bool FlowTrafficSupported { get; init; }

    /// <summary>Coverage state for endpoint-pair traffic, separate from process totals.</summary>
    public ProcessNetworkQuality FlowQuality { get; init; }
}

/// <summary>Stable endpoint-pair identity within one Windows process lifetime.</summary>
public sealed record ProcessNetworkFlowIdentity(
    int ProcessId,
    long CreationTicks,
    TransportProtocol Protocol,
    string LocalEndpoint,
    string RemoteEndpoint);

/// <summary>
/// Converts service-generation counters into totals observed by one client monitoring session.
/// Rates remain service event-time rates; this class never derives them from snapshot arrival time.
/// </summary>
public sealed class ProcessNetworkSession
{
    private const int MaximumLifetimes = 8192;
    // Absent lifetimes keep Since-start totals; beyond this the longest-absent are dropped and totals become partial.
    private const int MaximumAbsentLifetimes = 1024;
    private bool _allProcesses;
    private const int FlowRetentionSeconds = 30;

    private static readonly IReadOnlySet<ProcessLifetimeIdentity> EmptyLifetimes =
        new HashSet<ProcessLifetimeIdentity>();

    private static readonly IReadOnlySet<ProcessNetworkFlowIdentity> EmptyFlows =
        new HashSet<ProcessNetworkFlowIdentity>();

    private readonly Dictionary<ProcessLifetimeIdentity, Lifetime> _lifetimes = [];
    private readonly Dictionary<ProcessLifetimeIdentity, ProcessNetworkReading> _lastReadings = [];
    private readonly Dictionary<ProcessNetworkFlowIdentity, FlowLifetime> _flows = [];
    private readonly Dictionary<ProcessNetworkFlowIdentity, ProcessNetworkFlowReading> _lastFlows = [];
    private Guid _generation;
    private Guid _subscriptionId;
    private long _lastSequence;
    private long _lastTimestampQpc;
    private long _frequency;
    private long _lastEventsLost;
    private long _lastDroppedEvents;
    private long _ratesBlockedUntilQpc;
    private long _flowRatesBlockedUntilQpc;
    private ProcessNetworkQuality _lastQuality;
    private bool _hasSnapshot;
    private bool _incomplete;
    private bool _flowTrafficSupported;

    /// <summary>Adds the most recent service snapshot using the service QPC clock for staleness.</summary>
    public ProcessNetworkFrame Add(ProcessNetworkSnapshot snapshot, long nowQpc)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (nowQpc < 0) throw new ArgumentOutOfRangeException(nameof(nowQpc));

        var quality = snapshot.Quality;
        if (!ValidSnapshot(snapshot))
            return Unavailable(nowQpc, snapshot.Frequency > 0 ? snapshot.Frequency : _frequency > 0 ? _frequency : 1);

        if (TryReplay(snapshot, nowQpc, out var replay)) return replay;
        var initial = !_hasSnapshot;
        var discontinuity = ObserveContinuity(snapshot, ref quality);
        var (readings, currentIdentities) = AddProcesses(snapshot, ref quality);
        var flowQuality = snapshot.FlowTrafficSupported ? snapshot.FlowQuality : ProcessNetworkQuality.None;
        var (flows, currentFlows) = AddFlows(snapshot, ref flowQuality);

        RememberSnapshot(snapshot);
        return Frame(snapshot, quality, flowQuality, readings, flows, nowQpc,
            discontinuity, currentIdentities, currentFlows, initial);
    }

    private static bool ValidSnapshot(ProcessNetworkSnapshot snapshot)
    {
        return !(snapshot.Frequency <= 0 || snapshot.TimestampQpc < 0 || snapshot.WindowStartQpc < 0 ||
                 snapshot.WindowEndQpc < snapshot.WindowStartQpc || snapshot.WindowEndQpc > snapshot.TimestampQpc ||
                 snapshot.Processes is null);
    }

    private bool TryReplay(ProcessNetworkSnapshot snapshot, long nowQpc, out ProcessNetworkFrame replay)
    {
        replay = null!;
        if (!_hasSnapshot) return false;
        if (snapshot.TimestampQpc < _lastTimestampQpc)
        {
            replay = Frame(snapshot, snapshot.Quality | ProcessNetworkQuality.Incomplete,
                snapshot.FlowTrafficSupported
                    ? snapshot.FlowQuality | ProcessNetworkQuality.Incomplete
                    : ProcessNetworkQuality.None, _lastReadings.Values, _lastFlows, nowQpc, true,
                EmptyLifetimes, EmptyFlows);
            return true;
        }

        if (!CanReplaySequence(snapshot)) return false;
        replay = ReplaySequence(snapshot, nowQpc);
        return true;
    }

    private bool CanReplaySequence(ProcessNetworkSnapshot snapshot)
    {
        return snapshot.Generation == _generation && !Reconnected(snapshot) && snapshot.Sequence <= _lastSequence;
    }

    private ProcessNetworkFrame ReplaySequence(ProcessNetworkSnapshot snapshot, long nowQpc)
    {
        var older = snapshot.Sequence < _lastSequence;
        return Frame(snapshot, snapshot.Quality,
            snapshot.FlowTrafficSupported ? snapshot.FlowQuality : ProcessNetworkQuality.None,
            _lastReadings.Values, _lastFlows, nowQpc, older,
            older ? EmptyLifetimes : SnapshotIdentities(snapshot),
            older ? EmptyFlows : SnapshotFlowIdentities(snapshot));
    }

    private bool Reconnected(ProcessNetworkSnapshot snapshot)
    {
        return _hasSnapshot && _subscriptionId != Guid.Empty && snapshot.SubscriptionId != Guid.Empty &&
               snapshot.SubscriptionId != _subscriptionId;
    }

    private bool ObserveContinuity(ProcessNetworkSnapshot snapshot, ref ProcessNetworkQuality quality)
    {
        var generationChanged = _hasSnapshot && snapshot.Generation != _generation;
        var reconnected = Reconnected(snapshot);
        var clockChanged = _hasSnapshot && snapshot.Frequency != _frequency;
        var gap = _hasSnapshot && !generationChanged && !reconnected && snapshot.Sequence != _lastSequence + 1;
        var discontinuity = generationChanged || reconnected || clockChanged;
        ObserveQuality(snapshot, discontinuity || gap, ref quality);

        if (discontinuity) quality |= ProcessNetworkQuality.Discontinuity;
        if (generationChanged || reconnected) ResetCounterBaselines();
        return discontinuity;
    }

    private void ResetCounterBaselines()
    {
        foreach (var lifetime in _lifetimes.Values) lifetime.ResetGeneration();
        foreach (var flow in _flows.Values) flow.Totals.ResetGeneration();
    }

    private void ObserveQuality(ProcessNetworkSnapshot snapshot, bool streamInterrupted,
        ref ProcessNetworkQuality quality)
    {
        var qualityIssue = (snapshot.Quality & (ProcessNetworkQuality.Incomplete |
                                                ProcessNetworkQuality.CapacityExceeded |
                                                ProcessNetworkQuality.Discontinuity)) != 0;
        var discontinuityStarted = snapshot.Quality.HasFlag(ProcessNetworkQuality.Discontinuity) &&
                                   !_lastQuality.HasFlag(ProcessNetworkQuality.Discontinuity);
        var interrupted = streamInterrupted || discontinuityStarted ||
                          snapshot.EventsLost != _lastEventsLost || snapshot.DroppedEvents != _lastDroppedEvents;
        if (interrupted)
        {
            _incomplete = true;
            _ratesBlockedUntilQpc = Math.Max(_ratesBlockedUntilQpc, snapshot.TimestampQpc);
            quality |= ProcessNetworkQuality.Incomplete;
        }

        if (qualityIssue)
        {
            _incomplete = true;
            quality |= ProcessNetworkQuality.Incomplete;
        }
    }

    private (List<ProcessNetworkReading> Readings, HashSet<ProcessLifetimeIdentity> CurrentIdentities)
        AddProcesses(ProcessNetworkSnapshot snapshot, ref ProcessNetworkQuality quality)
    {
        var readings = new List<ProcessNetworkReading>(snapshot.Processes.Count);
        var currentIdentities = new HashSet<ProcessLifetimeIdentity>();
        foreach (var reading in snapshot.Processes)
        {
            if (!ValidReading(reading))
            {
                quality |= ProcessNetworkQuality.Incomplete;
                _incomplete = true;
                continue;
            }

            var identity = reading.Identity;
            currentIdentities.Add(identity);
            var lifetime = GetProcessLifetime(identity);
            if (lifetime is null)
            {
                _incomplete = true;
                quality |= ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.CapacityExceeded;
                continue;
            }

            ObserveProcessCounters(lifetime, reading, snapshot.TimestampQpc, ref quality);
            lifetime.AbsentSinceQpc = 0;

            var adjusted = reading with { ReceivedBytes = lifetime.Received, SentBytes = lifetime.Sent };
            _lastReadings[identity] = adjusted;
            readings.Add(adjusted);
        }

        if (_lastReadings.Count - currentIdentities.Count > MaximumAbsentLifetimes)
            DropLongestAbsent(currentIdentities, snapshot.TimestampQpc, ref quality);
        foreach (var identity in _lastReadings.Keys)
            if (!currentIdentities.Contains(identity))
            {
                var lifetime = _lifetimes[identity];
                if (lifetime.AbsentSinceQpc == 0) lifetime.AbsentSinceQpc = snapshot.TimestampQpc;
                // Keep the rate-less copy, so every later frame and retained capture shares one instance.
                ref var reading = ref CollectionsMarshal.GetValueRefOrNullRef(_lastReadings, identity);
                if (HasRates(reading)) reading = reading with { ReceiveBytesPerSecond = null, SendBytesPerSecond = null };
                readings.Add(reading);
            }

        return (readings, currentIdentities);
    }

    private void DropLongestAbsent(HashSet<ProcessLifetimeIdentity> currentIdentities, long timestampQpc,
        ref ProcessNetworkQuality quality)
    {
        var absent = _lastReadings.Keys.Where(identity => !currentIdentities.Contains(identity))
            .OrderBy(identity => _lifetimes[identity].AbsentSinceQpc is var since and > 0 ? since : timestampQpc)
            .ToArray();
        foreach (var identity in absent.Take(absent.Length - MaximumAbsentLifetimes))
        {
            _lifetimes.Remove(identity);
            _lastReadings.Remove(identity);
        }

        _incomplete = true;
        quality |= ProcessNetworkQuality.Incomplete;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Lifetime? GetProcessLifetime(ProcessLifetimeIdentity identity)
    {
        if (_lifetimes.TryGetValue(identity, out var lifetime)) return lifetime;
        if (_lifetimes.Count == MaximumLifetimes) return null;
        lifetime = new Lifetime();
        _lifetimes.Add(identity, lifetime);
        return lifetime;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ObserveProcessCounters(Lifetime lifetime, ProcessNetworkReading reading, long timestampQpc,
        ref ProcessNetworkQuality quality)
    {
        if (lifetime.HasBaseline &&
            (reading.ReceivedBytes < lifetime.LastReceived || reading.SentBytes < lifetime.LastSent))
        {
            _incomplete = true;
            quality |= ProcessNetworkQuality.Incomplete;
            _ratesBlockedUntilQpc = Math.Max(_ratesBlockedUntilQpc, timestampQpc);
            lifetime.ResetGeneration();
        }

        if (lifetime.Add(reading.ReceivedBytes, reading.SentBytes))
        {
            _incomplete = true;
            quality |= ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.CapacityExceeded;
        }
    }

    private static bool ValidReading(ProcessNetworkReading reading)
    {
        return !(reading is null || reading.ProcessId <= 0 || reading.CreationTicks <= 0 ||
                 reading.ReceivedBytes < 0 || reading.SentBytes < 0);
    }

    private void RememberSnapshot(ProcessNetworkSnapshot snapshot)
    {
        if (!_hasSnapshot) _ratesBlockedUntilQpc = Math.Max(_ratesBlockedUntilQpc, snapshot.TimestampQpc);
        _generation = snapshot.Generation;
        if (snapshot.SubscriptionId != Guid.Empty) _subscriptionId = snapshot.SubscriptionId;
        _lastSequence = snapshot.Sequence;
        _lastTimestampQpc = snapshot.TimestampQpc;
        _frequency = snapshot.Frequency;
        _lastEventsLost = snapshot.EventsLost;
        _lastDroppedEvents = snapshot.DroppedEvents;
        _lastQuality = snapshot.Quality;
        _hasSnapshot = true;
        _flowTrafficSupported = snapshot.FlowTrafficSupported;
        _allProcesses = snapshot.AllProcesses;
    }

    /// <summary>Publishes retained session totals while the service has no usable snapshot.</summary>
    public ProcessNetworkFrame Unavailable(long nowQpc, long frequency)
    {
        if (nowQpc < 0) throw new ArgumentOutOfRangeException(nameof(nowQpc));
        if (frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));
        _incomplete = true;
        _ratesBlockedUntilQpc = Math.Max(_ratesBlockedUntilQpc, nowQpc);
        _flowRatesBlockedUntilQpc = Math.Max(_flowRatesBlockedUntilQpc, nowQpc);
        return new ProcessNetworkFrame(nowQpc, frequency,
            ProcessNetworkQuality.Unavailable | ProcessNetworkQuality.Incomplete,
            _lastReadings.Values.Select(reading => reading with
            {
                ReceiveBytesPerSecond = null, SendBytesPerSecond = null
            }).ToArray())
        {
            Flows = _lastFlows.Values.Select(reading => reading with
            {
                ReceiveBytesPerSecond = null, SendBytesPerSecond = null
            }).ToArray(),
            CurrentLifetimes = EmptyLifetimes,
            CurrentFlows = EmptyFlows,
            AllProcesses = _allProcesses,
            FlowTrafficSupported = _flowTrafficSupported,
            FlowQuality = ProcessNetworkQuality.Unavailable | ProcessNetworkQuality.Incomplete
        };
    }

    /// <summary>Starts a new client monitoring session without retaining observed traffic.</summary>
    public void Reset()
    {
        _allProcesses = false;
        _lifetimes.Clear();
        _lastReadings.Clear();
        _flows.Clear();
        _lastFlows.Clear();
        _generation = _subscriptionId = Guid.Empty;
        _lastSequence = _lastTimestampQpc =
            _frequency = _lastEventsLost = _lastDroppedEvents = _ratesBlockedUntilQpc = 0;
        _flowRatesBlockedUntilQpc = 0;
        _lastQuality = ProcessNetworkQuality.None;
        _hasSnapshot = _incomplete = false;
        _flowTrafficSupported = false;
    }

    private static bool HasRates(ProcessNetworkReading reading) =>
        reading.ReceiveBytesPerSecond is not null || reading.SendBytesPerSecond is not null;

    private ProcessNetworkFrame Frame(ProcessNetworkSnapshot snapshot, ProcessNetworkQuality quality,
        ProcessNetworkQuality flowQuality,
        IEnumerable<ProcessNetworkReading> readings,
        IEnumerable<KeyValuePair<ProcessNetworkFlowIdentity, ProcessNetworkFlowReading>> flows, long nowQpc,
        bool forceNoRates, IReadOnlySet<ProcessLifetimeIdentity> currentLifetimes,
        IReadOnlySet<ProcessNetworkFlowIdentity> currentFlows, bool warmingUp = false)
    {
        var stale = IsStale(snapshot, nowQpc);
        var freshWindow = snapshot.WindowStartQpc >= _ratesBlockedUntilQpc &&
                          snapshot.WindowEndQpc > snapshot.WindowStartQpc;
        var ratesAvailable = CanPublishProcessRates(quality, forceNoRates, stale, freshWindow);
        quality = PublishedProcessQuality(quality, stale, freshWindow, warmingUp, forceNoRates);
        var (flowRatesAvailable, adjustedFlowQuality) = FlowRateState(snapshot, flowQuality, ratesAvailable, stale);
        return new ProcessNetworkFrame(snapshot.TimestampQpc, snapshot.Frequency, quality,
            readings.Select(reading => !HasRates(reading) || ratesAvailable && currentLifetimes.Contains(reading.Identity)
                ? reading
                : reading with
                {
                    ReceiveBytesPerSecond = null, SendBytesPerSecond = null
                }).ToArray())
        {
            Flows = flows.Select(pair =>
            {
                var (identity, reading) = pair;
                if (flowRatesAvailable)
                {
                    if (currentFlows.Contains(identity) && _flows.TryGetValue(identity, out var flow))
                    {
                        if (snapshot.WindowStartQpc >= flow.RatesBlockedUntilQpc) return reading;
                        adjustedFlowQuality |= ProcessNetworkQuality.Incomplete;
                    }
                }

                return reading with { ReceiveBytesPerSecond = null, SendBytesPerSecond = null };
            }).ToArray(),
            WindowStartQpc = snapshot.WindowStartQpc,
            WindowEndQpc = snapshot.WindowEndQpc,
            CurrentLifetimes = currentLifetimes,
            CurrentFlows = currentFlows,
            AllProcesses = snapshot.AllProcesses,
            FlowTrafficSupported = snapshot.FlowTrafficSupported,
            FlowQuality = snapshot.FlowTrafficSupported ? adjustedFlowQuality : ProcessNetworkQuality.None
        };
    }

    private static bool IsStale(ProcessNetworkSnapshot snapshot, long nowQpc)
    {
        return nowQpc < snapshot.TimestampQpc || (nowQpc - snapshot.TimestampQpc) / (double)snapshot.Frequency > 3;
    }

    private static bool CanPublishProcessRates(ProcessNetworkQuality quality, bool forceNoRates, bool stale,
        bool freshWindow)
    {
        return !forceNoRates && !stale && freshWindow && !quality.HasFlag(ProcessNetworkQuality.Unavailable) &&
               !quality.HasFlag(ProcessNetworkQuality.WarmingUp);
    }

    private ProcessNetworkQuality PublishedProcessQuality(ProcessNetworkQuality quality, bool stale, bool freshWindow,
        bool warmingUp, bool forceNoRates)
    {
        if (stale) quality |= ProcessNetworkQuality.Unavailable | ProcessNetworkQuality.Incomplete;
        else if (!freshWindow)
            quality |= warmingUp ? ProcessNetworkQuality.WarmingUp : ProcessNetworkQuality.Incomplete;
        else if (forceNoRates) quality |= ProcessNetworkQuality.Incomplete;
        if (_incomplete) quality |= ProcessNetworkQuality.Incomplete;
        return quality;
    }

    private (bool RatesAvailable, ProcessNetworkQuality Quality) FlowRateState(ProcessNetworkSnapshot snapshot,
        ProcessNetworkQuality quality, bool processRatesAvailable, bool stale)
    {
        var available = processRatesAvailable && snapshot.FlowTrafficSupported &&
                        snapshot.WindowStartQpc >= _flowRatesBlockedUntilQpc &&
                        !quality.HasFlag(ProcessNetworkQuality.Unavailable) &&
                        !quality.HasFlag(ProcessNetworkQuality.WarmingUp);
        if (stale) quality |= ProcessNetworkQuality.Unavailable | ProcessNetworkQuality.Incomplete;
        else if (!available && snapshot.FlowTrafficSupported)
            quality |= ProcessNetworkQuality.Incomplete;
        return (available, quality);
    }

    private static IReadOnlySet<ProcessLifetimeIdentity> SnapshotIdentities(ProcessNetworkSnapshot snapshot)
    {
        return snapshot.Processes.Where(reading => reading is { ProcessId: > 0, CreationTicks: > 0 })
            .Select(reading => reading.Identity).ToHashSet();
    }

    /// <returns>The published flows with their identities, and the identities present in this snapshot.</returns>
    private (List<KeyValuePair<ProcessNetworkFlowIdentity, ProcessNetworkFlowReading>> Flows,
        IReadOnlySet<ProcessNetworkFlowIdentity> Current) AddFlows(ProcessNetworkSnapshot snapshot,
            ref ProcessNetworkQuality flowQuality)
    {
        if (!snapshot.FlowTrafficSupported || snapshot.Flows is null) return ([], EmptyFlows);
        var flows = new List<KeyValuePair<ProcessNetworkFlowIdentity, ProcessNetworkFlowReading>>(snapshot.Flows.Count);
        var currentFlows = new HashSet<ProcessNetworkFlowIdentity>(snapshot.Flows.Count);
        foreach (var reading in snapshot.Flows)
        {
            if (!ValidFlowIdentity(reading))
            {
                flowQuality |= ProcessNetworkQuality.Incomplete;
                continue;
            }

            // A reading with a valid identity counts as current even when its counters are rejected.
            var identity = FlowIdentity(reading);
            currentFlows.Add(identity);
            if (reading.ReceivedBytes < 0 || reading.SentBytes < 0)
            {
                flowQuality |= ProcessNetworkQuality.Incomplete;
                continue;
            }

            var flow = GetFlowLifetime(identity, snapshot.TimestampQpc);
            if (flow is null)
            {
                flowQuality |= ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.CapacityExceeded;
                continue;
            }

            ObserveFlowCounters(flow, reading, snapshot.TimestampQpc, ref flowQuality);
            var adjusted = reading with { ReceivedBytes = flow.Totals.Received, SentBytes = flow.Totals.Sent };
            _lastFlows[identity] = adjusted;
            flows.Add(new(identity, adjusted));
        }

        PruneFlows(snapshot.TimestampQpc, snapshot.Frequency);
        foreach (var (identity, reading) in _lastFlows)
            if (!currentFlows.Contains(identity))
                flows.Add(new(identity, reading with { ReceiveBytesPerSecond = null, SendBytesPerSecond = null }));
        return (flows, currentFlows);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private FlowLifetime? GetFlowLifetime(ProcessNetworkFlowIdentity identity, long timestampQpc)
    {
        if (_flows.TryGetValue(identity, out var lifetime)) return lifetime;
        if (_flows.Count == MaximumLifetimes) return null;
        // The service rate includes traffic before this client baseline for a newly observed endpoint pair.
        lifetime = new FlowLifetime { RatesBlockedUntilQpc = timestampQpc };
        _flows.Add(identity, lifetime);
        return lifetime;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ObserveFlowCounters(FlowLifetime flow, ProcessNetworkFlowReading reading, long timestampQpc,
        ref ProcessNetworkQuality flowQuality)
    {
        if (flow.Totals.HasBaseline && (reading.CounterEpoch != flow.CounterEpoch ||
                                        reading.ReceivedBytes < flow.Totals.LastReceived ||
                                        reading.SentBytes < flow.Totals.LastSent))
        {
            flowQuality |= ProcessNetworkQuality.Incomplete;
            flow.RatesBlockedUntilQpc = Math.Max(flow.RatesBlockedUntilQpc, timestampQpc);
            flow.Totals.ResetGeneration();
        }

        flow.CounterEpoch = reading.CounterEpoch;
        if (flow.Totals.Add(reading.ReceivedBytes, reading.SentBytes))
            flowQuality |= ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.CapacityExceeded;
        flow.SeenAtQpc = timestampQpc;
    }

    // A null endpoint throws, as it always has; ProcessNetworkSessionTests pins that behaviour.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ValidFlowIdentity(ProcessNetworkFlowReading reading)
    {
        return !(reading is null || reading.ProcessId <= 0 || reading.CreationTicks <= 0 ||
                 !Enum.IsDefined(reading.Protocol) || reading.LocalEndpoint.Length == 0 ||
                 reading.RemoteEndpoint.Length == 0);
    }

    private static IReadOnlySet<ProcessNetworkFlowIdentity> SnapshotFlowIdentities(ProcessNetworkSnapshot snapshot)
    {
        if (!snapshot.FlowTrafficSupported) return EmptyFlows;
        return (snapshot.Flows ?? []).Where(reading => reading is
            {
                ProcessId: > 0, CreationTicks: > 0,
                LocalEndpoint.Length: > 0, RemoteEndpoint.Length: > 0
            } && Enum.IsDefined(reading.Protocol))
            .Select(FlowIdentity).ToHashSet();
    }

    private static ProcessNetworkFlowIdentity FlowIdentity(ProcessNetworkFlowReading reading)
    {
        return new ProcessNetworkFlowIdentity(reading.ProcessId, reading.CreationTicks, reading.Protocol,
            reading.LocalEndpoint, reading.RemoteEndpoint);
    }

    private void PruneFlows(long timestampQpc, long frequency)
    {
        var retention = checked(frequency * FlowRetentionSeconds);
        foreach (var (identity, flow) in _flows)
            if (timestampQpc - flow.SeenAtQpc > retention)
            {
                _flows.Remove(identity);
                _lastFlows.Remove(identity);
            }
    }

    private sealed class FlowLifetime
    {
        internal Lifetime Totals { get; } = new();
        internal long CounterEpoch { get; set; }
        internal long SeenAtQpc { get; set; }
        internal long RatesBlockedUntilQpc { get; set; }
    }

    private sealed class Lifetime
    {
        internal long LastReceived { get; private set; }
        internal long LastSent { get; private set; }
        internal long Received { get; private set; }
        internal long Sent { get; private set; }
        internal bool HasBaseline { get; private set; }
        internal long AbsentSinceQpc { get; set; }

        internal bool Add(long received, long sent)
        {
            var clipped = false;
            if (HasBaseline)
            {
                (Received, clipped) = SaturatingAdd(Received, received - LastReceived);
                var sentResult = SaturatingAdd(Sent, sent - LastSent);
                Sent = sentResult.Total;
                clipped |= sentResult.Clipped;
            }

            LastReceived = received;
            LastSent = sent;
            HasBaseline = true;
            return clipped;
        }

        internal void ResetGeneration()
        {
            HasBaseline = false;
        }

        private static (long Total, bool Clipped) SaturatingAdd(long total, long delta)
        {
            return delta > long.MaxValue - total
                ? (long.MaxValue, true)
                : (total + delta, false);
        }
    }
}
