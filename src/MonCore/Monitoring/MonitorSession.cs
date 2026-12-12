// These tasks must start even during cancellation; the worker or bounded shutdown owns cancellation.
// ReSharper disable MethodSupportsCancellation

using System.Diagnostics;
using System.Security;

// ReSharper disable GrammarMistakeInComment

namespace MonCore.Monitoring;

/// <summary>Why the latest capture is incomplete.</summary>
public enum SamplingError
{
    CpuUnavailable,
    ReadingsUnavailable,

    /// <summary>Windows cannot report this machine's CPU, such as with more than one processor group.</summary>
    CpuUnsupported,

    /// <summary>Process enumeration failed; system resources remain useful.</summary>
    // Keep the public sampling status contract stable.
    // ReSharper disable once UnusedMember.Global
    ProcessesUnavailable
}

/// <summary>The resource targets and retention rules one capture uses.</summary>
/// <param name="Retain">Processes kept in compacted history even when idle, such as pins and the selection.</param>
/// <param name="RetainAll">Keep every process, for the All choice of the process count.</param>
/// <param name="NetworkInterfaceId">The manually selected network adapter, or <see langword="null"/> for automatic selection.</param>
public sealed record SamplingOptions(
    string? PrimaryDrive = null,
    string? SecondaryDrive = null,
    Func<ProcessUsage, bool>? Retain = null,
    bool RetainAll = false,
    string? NetworkInterfaceId = null)
{
    /// <summary>Latest nonblocking service observation; captured with these sampling choices.</summary>
    public ProcessNetworkSnapshot? ProcessNetwork { get; init; }

    public Guid ProcessNetworkSessionId { get; init; }

    public IReadOnlyList<string> NetworkProbeTargets { get; init; } = [];

    /// <summary>Latest validated CPU temperature from the optional local sensor service.</summary>
    public CpuTemperatureReading? CpuTemperature { get; init; }

    public IReadOnlyList<HardwareFanReading> HardwareFans { get; init; } = [];
    public bool IncludeDiskTemperatures { get; init; }

    /// <summary>Persistent GPU device identity, or null to follow the busiest engine across all GPUs.</summary>
    public string? GpuDeviceId { get; init; }

    /// <summary>Resolve the sampled adapter's persistent identity for per-device display preferences.</summary>
    public bool IncludeGpuDeviceIdentity { get; init; }
}

/// <summary>One complete capture: the full sample, its service frame, and a partial failure if there was one.</summary>
public sealed record CapturedFrame(MonitorSample Full, ServiceFrame? Services = null, SamplingError? Error = null)
{
    /// <summary>Endpoint observation taken in the same sampling pass, regardless of Connections tab visibility.</summary>
    public NetworkConnectionsFrame? Connections { get; init; }

    /// <summary>Already-accounted source traffic; never rebase its rates or replace its owner metadata.</summary>
    public ProcessNetworkFrame? ObservedNetwork { get; init; }
}

/// <summary>Reads one capture each tick on the sampling thread.</summary>
public interface IFrameSource : IDisposable
{
    /// <summary>Supported features of this implementation; each captured reading can still be unavailable.</summary>
    CollectorCapabilities Capabilities => CollectorCapabilities.None;

    CapturedFrame Capture(SamplingOptions options);

    /// <summary>Drop baselines after a failed capture so the next one starts a new interval.</summary>
    void Reset();
}

/// <summary>
/// Captures a frame every second on a dedicated thread and records it in history on the UI thread.
/// </summary>
/// <remarks>
/// Capture never waits for the UI: a stalled dispatcher would otherwise delay the next capture and stretch the
/// sampling interval past the chart's gap threshold. The queue keeps a bounded backlog and records a gap if
/// older pending frames were dropped. History, the latest samples and <see cref="Error"/> change on the thread
/// <c>post</c> runs it on.
/// </remarks>
public sealed class MonitorSession(
    Func<IFrameSource> createSource,
    Func<SamplingOptions> options,
    Action<Action> post,
    TimeSpan? interval = null,
    ProcessIdentityPolicy? identityPolicy = null,
    bool retainUsageHistory = false,
    bool retainConnectionHistory = true,
    bool retainConnectionProcessSamples = true)
{
    internal MonitorSession(Func<IFrameSource> createSource, Func<SamplingOptions> options, Action<Action> post,
        TimeSpan interval, Func<long> getTimestamp) : this(createSource, options, post, interval)
    {
        _getTimestamp = getTimestamp;
    }

    internal const int PendingFrameLimit = 120;
    internal const int DrainBatchSize = 24;
    internal static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1);
    private readonly object _pendingLock = new();
    private readonly Queue<Pending> _pending = new();
    private (DateTimeOffset Timestamp, long MonotonicTimestamp)? _pendingGap;
    private readonly TimeSpan _interval = interval ?? DefaultInterval;
    private readonly Func<long> _getTimestamp = Stopwatch.GetTimestamp;
    private bool _drainScheduled;
    private volatile bool _closed;
    private long _historyClockOffset;
    private readonly ProcessNetworkSession _network = new();

    private readonly Dictionary<ProcessLifetimeIdentity, (ProcessUsage Process, long SeenAt)> _networkOwners = [];

    // Per-tick scratch for the drain thread, plus last tick's connection owners to reuse when unchanged.
    private readonly HashSet<ProcessLifetimeIdentity> _retainedNetworkLifetimes = [];
    private readonly HashSet<ProcessLifetimeIdentity> _connectionOwnerLifetimes = [];
    private Dictionary<ProcessLifetimeIdentity, ProcessUsage> _connectionOwners = [];
    private Dictionary<ProcessLifetimeIdentity, ProcessUsage> _nextConnectionOwners = [];
    private Guid _networkSessionId;
    private long _nextPerformanceAttemptId;
    private long _nextPerformanceDrainId;
    private long _performanceDrainPostedAt;
    private long _performanceDrainGeneration;
    private long _performanceDrainId;
    private long _performanceEvictionGeneration;
    private int _performanceEvictedFrames;

    internal IMonitorPerformanceLog? PerformanceLog { get; set; }

    internal long CurrentPerformanceDrainId { get; private set; }
    internal long CurrentPerformanceGeneration { get; private set; }

    /// <summary>Live client-session traffic; never persisted or rebased with resource history.</summary>
    public ProcessNetworkFrame? ProcessNetwork { get; private set; }

    /// <summary>Compacted samples, oldest first.</summary>
    public MonitorHistory History { get; } = new();

    /// <summary>Complete service frames within configured retention and the observation budget.</summary>
    public ServiceHistory Services { get; } = new();

    /// <summary>Connection observations aligned with resource history for Capture mode.</summary>
    public ConnectionHistory Connections { get; } = new(retainProcessSamples: retainConnectionProcessSamples);

    /// <summary>Per-app totals since WinMon started, from every live full sample.</summary>
    public UsageLedger Usage { get; } = new(DateTimeOffset.Now, identityPolicy);

    public UsageHistory UsageHistory { get; } = new(identityPolicy: identityPolicy);

    public InvestigationHistory CaptureInvestigation()
    {
        return InvestigationHistory.Capture(this);
    }

    public void RestoreInvestigation(InvestigationHistory? history)
    {
        history?.Restore(this);
    }

    /// <summary>The newest compacted sample, the same instance history ends with.</summary>
    public MonitorSample? Latest { get; private set; }

    /// <summary>The newest sample before compaction, so live ranking and group totals are exact.</summary>
    public MonitorSample? LatestFull { get; private set; }

    /// <summary>Whether this session has drained a sample it captured itself.</summary>
    /// <remarks>
    /// Samples restored after an update restart set <see cref="Latest"/> but not this, so only a live capture can
    /// prove a new version healthy.
    /// </remarks>
    public bool HasLiveSample { get; private set; }

    /// <summary>Whether a live capture has shown this build sampling as well as this machine allows.</summary>
    /// <remarks>
    /// An update's new version must prove this or be rolled back. A machine whose CPU Windows cannot report proves
    /// it every time, or it could never update; a CPU read that fails for any other reason does not.
    /// </remarks>
    public bool IsHealthy => HasLiveSample && Error is null or SamplingError.CpuUnsupported;

    /// <summary>Why the most recent capture is incomplete, or null when it succeeded.</summary>
    public SamplingError? Error { get; private set; }

    /// <summary>Raised after queued captures, including failed ones, have been recorded.</summary>
    public event Action? Recorded;

    /// <summary>
    /// Raised for each live full sample as a drain records it, in order, before <see cref="Recorded"/>; a drain of
    /// several frames raises it once per frame. Discarded pending frames are represented by one gap.
    /// Restored and synthetic samples recorded through
    /// <see cref="Record"/> do not raise it.
    /// </summary>
    public event Action<MonitorSample>? LiveSampleRecorded;

    /// <summary>Capture until cancelled. Completes without throwing when cancelled.</summary>
    public Task Run(CancellationToken cancellationToken)
    {
        // The synchronous loop must keep its dedicated thread between ticks, even when the pool is starved.
        return Task.Factory.StartNew(() => Collect(cancellationToken), CancellationToken.None,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
    }

    /// <summary>Ignore captures that are still queued or arrive later, while the owner shuts down.</summary>
    public void Close()
    {
        lock (_pendingLock)
        {
            _closed = true;
            _pending.Clear();
            _pendingGap = null;
        }
    }

    /// <summary>Align future live samples with history rebased onto this boot's clock.</summary>
    public void SetHistoryClockOffset(long offset)
    {
        _historyClockOffset = offset;
    }

    /// <summary>Offset shared by restored observations and subsequent live samples.</summary>
    public long HistoryClockOffset => _historyClockOffset;

    /// <summary>Install a merged startup recording without feeding Usage, live events, or trend archives.</summary>
    public void ReplaceRestoredHistory(IReadOnlyList<MonitorSample> samples, long liveOffset)
    {
        History.Replace(samples);
        SetHistoryClockOffset(liveOffset);
        Latest = History.Latest;
        LatestFull = null;
    }

    /// <summary>Fill historical resource intervals without replaying live state or changing the running clock.</summary>
    public int BackfillResourceHistory(IReadOnlyList<MonitorSample> samples, RestartClock clock, DateTimeOffset now)
    {
        if (_closed || Latest is null || samples.Count == 0) return 0;
        var existing = History.Samples;
        var retained = new HashSet<MonitorSample>(existing, ReferenceEqualityComparer.Instance);
        var historical = samples.Where(sample => sample.Timestamp <= Latest.Timestamp).ToArray();
        var merged = RecentResourceHistory.Merge(existing, historical, clock, now, History.Capacity, _historyClockOffset);
        var imported = merged.Samples.Count(sample => sample.ResourceOnly && !retained.Contains(sample));
        if (imported > 0) History.Replace(merged.Samples);
        return imported;
    }

    /// <summary>Record a frame as a drain would, without raising <see cref="Recorded"/>.</summary>
    /// <remarks>
    /// Only a frame with its full sample feeds <see cref="Usage"/>: live frames carry one, while samples restored
    /// after an update restart are compacted only and must not be counted twice.
    /// </remarks>
    public void Record(MonitorSample compacted, MonitorSample? full = null, ServiceFrame? services = null,
        NetworkConnectionsFrame? connections = null, ProcessNetworkFrame? network = null)
    {
        History.Add(compacted);
        Latest = compacted;
        LatestFull = full;
        Services.Resize(History.Capacity);
        if (services is not null) Services.Add(services);
        if (retainUsageHistory) UsageHistory.Resize(History.Capacity);
        if (full is { ResourceOnly: false })
        {
            Usage.Add(full);
            if (retainUsageHistory) UsageHistory.Add(full);
        }

        if (retainConnectionHistory && (full is not null || connections is not null || network is not null))
        {
            Connections.Resize(History.Capacity);
            Connections.Add(compacted, connections, ConnectionOwners(connections, full, network), network);
        }
    }

    private void Collect(CancellationToken cancellationToken)
    {
        IFrameSource? source = null;
        var current = new SamplingOptions();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_interval, TimeSpan.Zero);
        var clock = Stopwatch.StartNew();
        try
        {
            RaiseCollectionPriority();
            CollectFrames(cancellationToken, clock, current, ref source);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            TryDispose(source);
        }
    }

    private static void RaiseCollectionPriority()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        }
        catch (Exception ex) when (ex is ThreadStateException or PlatformNotSupportedException or
                                       SecurityException)
        {
            Trace.TraceWarning("WinMon could not raise sampling priority: {0}", ex);
        }
    }

    private void CollectFrames(CancellationToken cancellationToken, Stopwatch clock, SamplingOptions current,
        ref IFrameSource? source)
    {
        var next = TimeSpan.Zero;
        var timing = new CollectionTiming();
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var due = next;
            next += _interval;
            var log = PerformanceLog;
            var attempt = BeginAttempt(log?.ActiveGeneration ?? 0, due, clock, ref timing);
            CaptureAttempt(cancellationToken, ref source, ref current, ref attempt);
            var remaining = TimeUntilNext(clock, ref next, out var scheduleReset);
            CompleteAttempt(log, in attempt, ref timing, scheduleReset);
            if (cancellationToken.WaitHandle.WaitOne(remaining)) break;
        } while (true);
    }

    private CollectionAttempt BeginAttempt(long generation, TimeSpan due, Stopwatch clock, ref CollectionTiming timing)
    {
        if (generation != timing.PreviousGeneration)
        {
            timing.PreviousStartedAt = 0;
            timing.PreviousGeneration = generation;
        }

        if (generation == 0) return default;
        var id = ++_nextPerformanceAttemptId;
        var startedAt = _getTimestamp();
        if (timing.ClockOrigin == 0) timing.ClockOrigin = startedAt - StopwatchTicks(clock.Elapsed);
        return new CollectionAttempt(generation, id, startedAt, timing.ClockOrigin + StopwatchTicks(due));
    }

    private void CaptureAttempt(CancellationToken cancellationToken, ref IFrameSource? source,
        ref SamplingOptions current, ref CollectionAttempt attempt)
    {
        try
        {
            current = options();
            // A source that cannot start is reported and retried on the next tick.
            source ??= createSource();
            var frame = attempt.Generation != 0 && source is IPerformanceFrameSource measured
                ? measured.Capture(current, ref attempt.Collector)
                : source.Capture(current);
            DeliverCaptured(frame, current, ref attempt);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var failedAt = _getTimestamp();
            Trace.TraceError("WinMon CPU sampling failed: {0}", ex);
            if (!TryReset(source))
            {
                // A source that cannot drop its baselines is replaced on the next tick.
                TryDispose(source);
                source = null;
            }

            attempt.Error = SamplingError.ReadingsUnavailable;
            Deliver(new Pending(failedAt, null, SamplingError.ReadingsUnavailable,
                Network: current.ProcessNetwork, NetworkSessionId: current.ProcessNetworkSessionId,
                FailedAt: DateTimeOffset.Now), attempt.Generation, attempt.Id);
            attempt.CapturedAt = failedAt;
        }
    }

    private void DeliverCaptured(CapturedFrame frame, SamplingOptions current, ref CollectionAttempt attempt)
    {
        attempt.CapturedAt = attempt.Generation == 0 ? 0 : _getTimestamp();
        var observedAt = _getTimestamp();
        var compacted = ProcessRetention.Compact(frame.Full, retain: current.Retain, retainAll: current.RetainAll);
        attempt.CompactedAt = attempt.Generation == 0 ? 0 : _getTimestamp();
        attempt.Error = frame.Error;
        if (attempt.Generation != 0)
        {
            attempt.ProcessCount = frame.Full.Processes.Count;
            attempt.EndpointCount = frame.Connections?.Connections.Count ?? 0;
        }

        Deliver(new Pending(observedAt, compacted, frame.Error, frame.Full, frame.Services, current.ProcessNetwork,
            current.ProcessNetworkSessionId, frame.Connections, ObservedNetwork: frame.ObservedNetwork),
            attempt.Generation, attempt.Id);
    }

    private static TimeSpan TimeUntilNext(Stopwatch clock, ref TimeSpan next, out bool scheduleReset)
    {
        var remaining = next - clock.Elapsed;
        scheduleReset = remaining < TimeSpan.Zero;
        if (!scheduleReset) return remaining;

        // Skip missed deadlines instead of accumulating a burst of catch-up captures.
        next = clock.Elapsed;
        return TimeSpan.Zero;
    }

    private static void CompleteAttempt(IMonitorPerformanceLog? log, in CollectionAttempt attempt,
        ref CollectionTiming timing, bool scheduleReset)
    {
        if (attempt.Generation == 0) return;
        if (log?.ActiveGeneration == attempt.Generation)
            log.Record(new SamplePerformanceObservation(attempt.Generation,
                attempt.CompactedAt == 0 ? attempt.CapturedAt : attempt.CompactedAt,
                attempt.Id, attempt.DueAt, attempt.StartedAt, timing.PreviousStartedAt,
                attempt.CapturedAt, attempt.CompactedAt, attempt.Collector, attempt.ProcessCount,
                attempt.EndpointCount, attempt.Error, scheduleReset));
        timing.PreviousStartedAt = attempt.StartedAt;
    }

    private struct CollectionTiming
    {
        public long ClockOrigin;
        public long PreviousStartedAt;
        public long PreviousGeneration;
    }

    private struct CollectionAttempt(long generation, long id, long startedAt, long dueAt)
    {
        public readonly long Generation = generation;
        public readonly long Id = id;
        public readonly long StartedAt = startedAt;
        public readonly long DueAt = dueAt;
        public CollectorPerformanceObservation Collector;
        public SamplingError? Error;
        public long CapturedAt;
        public long CompactedAt;
        public int? ProcessCount;
        public int? EndpointCount;
    }

    private static bool TryReset(IFrameSource? source)
    {
        try
        {
            source?.Reset();
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceError("WinMon could not reset sampling: {0}", ex);
            return false;
        }
    }

    private static void TryDispose(IFrameSource? source)
    {
        try
        {
            source?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceError("WinMon could not release sampling resources: {0}", ex);
        }
    }

    private void Deliver(Pending pending, long generation, long attemptId)
    {
        if (generation != 0)
            pending = new MeasuredPending(pending, generation, attemptId, _getTimestamp());
        lock (_pendingLock)
        {
            if (_closed) return;
            if (_pending.Count == PendingFrameLimit)
            {
                var dropped = _pending.Dequeue();
                if (generation != 0)
                {
                    if (_performanceEvictionGeneration != generation)
                    {
                        _performanceEvictionGeneration = generation;
                        _performanceEvictedFrames = 0;
                    }

                    _performanceEvictedFrames++;
                }

                _pendingGap = dropped.Sample is { } sample
                    ? (sample.Timestamp, sample.MonotonicTimestamp)
                    : (dropped.FailedAt, dropped.ObservedAt);
            }

            _pending.Enqueue(pending);
            if (_drainScheduled) return;
            _drainScheduled = true;
        }

        PostDrain();
    }

    private void PostDrain()
    {
        var log = PerformanceLog;
        var generation = log?.ActiveGeneration ?? 0;
        if (generation != 0)
        {
            _performanceDrainGeneration = generation;
            _performanceDrainId = ++_nextPerformanceDrainId;
            _performanceDrainPostedAt = _getTimestamp();
        }
        else
        {
            _performanceDrainGeneration = 0;
            _performanceDrainId = 0;
            _performanceDrainPostedAt = 0;
        }

        try
        {
            post(Drain);
        }
        catch
        {
            lock (_pendingLock)
            {
                _drainScheduled = false;
            }

            throw;
        }
    }

    private void Drain()
    {
        var log = PerformanceLog;
        var generation = _performanceDrainGeneration;
        var drainId = _performanceDrainId;
        var postedAt = _performanceDrainPostedAt;
        var timing = new DrainTiming(generation);
        var startedAt = timing.Timestamp(_getTimestamp);
        try
        {
            var changed = false;
            for (var i = 0; i < DrainBatchSize && TakePending(out var gap) is { } pending; i++)
            {
                if (_closed) break;
                if (gap is { } dropped)
                {
                    RecordGap(dropped, ref timing, ref changed);
                    if (_closed) break;
                }

                timing.Attribute(pending);
                changed |= RecordDrainedFrame(pending, ref timing);
            }

            if (changed && !_closed) NotifyDrainRecorded(drainId, generation);
        }
        finally
        {
            FinishDrain(log, drainId, postedAt, startedAt, in timing);
        }
    }

    private void RecordGap((DateTimeOffset Timestamp, long MonotonicTimestamp) dropped, ref DrainTiming timing,
        ref bool changed)
    {
        timing.SyntheticGaps++;
        var startedAt = timing.Timestamp(_getTimestamp);
        try
        {
            var sample = Shift(new MonitorSample(dropped.Timestamp, null, [], 0, true, dropped.MonotonicTimestamp));
            try
            {
                Record(sample, sample, new ServiceFrame(sample, [], false));
            }
            finally
            {
                timing.AddHistoryTime(startedAt, _getTimestamp);
            }

            changed = true;
            NotifyLiveSample(sample, ref timing);
        }
        catch (Exception ex)
        {
            Trace.TraceError("WinMon could not record a sampling gap: {0}", ex);
        }
    }

    private bool RecordDrainedFrame(Pending pending, ref DrainTiming timing)
    {
        var startedAt = timing.Timestamp(_getTimestamp);
        try
        {
            MonitorSample? full;
            try
            {
                full = RecordPending(pending);
            }
            finally
            {
                timing.AddHistoryTime(startedAt, _getTimestamp);
            }

            if (full is not null) NotifyLiveSample(full, ref timing);
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceError("WinMon could not record a sample: {0}", ex);
            return false;
        }
    }

    private void NotifyLiveSample(MonitorSample sample, ref DrainTiming timing)
    {
        var startedAt = timing.Timestamp(_getTimestamp);
        try
        {
            LiveSampleRecorded?.Invoke(sample);
        }
        finally
        {
            timing.AddSubscriberTime(startedAt, _getTimestamp);
        }
    }

    private void NotifyDrainRecorded(long drainId, long generation)
    {
        CurrentPerformanceDrainId = drainId;
        CurrentPerformanceGeneration = generation;
        try
        {
            Recorded?.Invoke();
        }
        finally
        {
            CurrentPerformanceDrainId = 0;
            CurrentPerformanceGeneration = 0;
        }
    }

    private void FinishDrain(IMonitorPerformanceLog? log, long drainId, long postedAt, long startedAt,
        in DrainTiming timing)
    {
        bool schedule;
        int pendingCount;
        var evictedFrames = 0;
        lock (_pendingLock)
        {
            schedule = !_closed && _pending.Count > 0;
            _drainScheduled = schedule;
            pendingCount = _pending.Count;
            if (_performanceEvictionGeneration == timing.Generation) evictedFrames = _performanceEvictedFrames;
        }

        if (schedule) PostDrain();
        var completedAt = timing.Timestamp(_getTimestamp);
        if (timing.Generation != 0 && log?.ActiveGeneration == timing.Generation)
            log.Record(new DrainPerformanceObservation(timing.Generation, completedAt, drainId, postedAt, startedAt,
                completedAt, timing.FirstAttemptId, timing.LastAttemptId, timing.OldestQueuedAt, timing.FrameCount,
                timing.AttributedFrameCount, timing.UnattributedFrameCount, pendingCount, evictedFrames,
                timing.SyntheticGaps, timing.HistoryTicks, timing.SubscriberTicks));
    }

    private struct DrainTiming(long generation)
    {
        internal readonly long Generation = generation;
        internal long FirstAttemptId;
        internal long LastAttemptId;
        internal long OldestQueuedAt;
        internal int FrameCount;
        internal int AttributedFrameCount;
        internal int UnattributedFrameCount;
        internal int SyntheticGaps;
        internal long HistoryTicks;
        internal long SubscriberTicks;

        internal readonly long Timestamp(Func<long> getTimestamp)
        {
            return Generation == 0 ? 0 : getTimestamp();
        }

        internal void AddHistoryTime(long startedAt, Func<long> getTimestamp)
        {
            if (Generation != 0) HistoryTicks += getTimestamp() - startedAt;
        }

        internal void AddSubscriberTime(long startedAt, Func<long> getTimestamp)
        {
            if (Generation != 0) SubscriberTicks += getTimestamp() - startedAt;
        }

        internal void Attribute(Pending pending)
        {
            if (Generation == 0) return;
            FrameCount++;
            if (pending is MeasuredPending measured && measured.Generation == Generation)
            {
                AttributedFrameCount++;
                if (FirstAttemptId == 0) FirstAttemptId = measured.AttemptId;
                LastAttemptId = measured.AttemptId;
                if (OldestQueuedAt == 0) OldestQueuedAt = measured.EnqueuedAt;
            }
            else
            {
                UnattributedFrameCount++;
            }
        }
    }

    private static long StopwatchTicks(TimeSpan duration)
    {
        return checked((long)(duration.TotalSeconds * Stopwatch.Frequency));
    }

    private Pending? TakePending(out (DateTimeOffset Timestamp, long MonotonicTimestamp)? gap)
    {
        lock (_pendingLock)
        {
            gap = _pendingGap;
            _pendingGap = null;
            return _pending.TryDequeue(out var pending) ? pending : null;
        }
    }

    private MonitorSample? RecordPending(Pending pending)
    {
        Error = pending.Error;
        UpdatePendingTraffic(pending);
        if (pending.Sample is null) return null;
        var sample = Shift(pending.Sample);
        var full = pending.Full is null ? null : Shift(pending.Full);
        var services = pending.Services;
        if (services is not null && _historyClockOffset != 0)
            services = services with { Sample = Shift(services.Sample) };
        Record(sample, full, services, pending.Connections, ProcessNetwork);
        HasLiveSample = true;
        return full;
    }

    private void UpdatePendingTraffic(Pending pending)
    {
        try
        {
            if (pending.ObservedNetwork is { } sourceOwned)
            {
                if (_networkSessionId != Guid.Empty)
                {
                    _network.Reset();
                    _networkOwners.Clear();
                    _networkSessionId = Guid.Empty;
                }

                ProcessNetwork = sourceOwned;
                return;
            }

            if (_networkSessionId != pending.NetworkSessionId)
            {
                _network.Reset();
                _networkOwners.Clear();
                _networkSessionId = pending.NetworkSessionId;
            }

            if (_networkSessionId == Guid.Empty) ProcessNetwork = null;
            else if (pending.Network is { } network)
                // Queueing behind the UI does not make a recorded observation stale.
                ProcessNetwork = _network.Add(network, pending.ObservedAt);
            else
                ProcessNetwork = _network.Unavailable(pending.ObservedAt, Stopwatch.Frequency);
            if (ProcessNetwork is { } traffic)
                ProcessNetwork = AttachNetworkOwners(traffic, pending.Full);
        }
        catch (Exception networkError)
        {
            Trace.TraceError("WinMon network accounting unavailable: {0}", networkError);
            ProcessNetwork = _network.Unavailable(pending.ObservedAt, Stopwatch.Frequency) with
            {
                CounterSessionId = _networkSessionId
            };
        }
    }

    private MonitorSample Shift(MonitorSample sample)
    {
        return _historyClockOffset == 0 || sample.MonotonicTimestamp <= 0
            ? sample
            : sample with { MonotonicTimestamp = checked(sample.MonotonicTimestamp + _historyClockOffset) };
    }

    private ProcessNetworkFrame AttachNetworkOwners(ProcessNetworkFrame frame, MonitorSample? full)
    {
        return AttachNetworkOwners(frame, full, _getTimestamp());
    }

    // Retention uses one timestamp in Stopwatch units; the default path captures it before touching cached state.
    internal ProcessNetworkFrame AttachNetworkOwners(ProcessNetworkFrame frame, MonitorSample? full, long now)
    {
        var retained = _retainedNetworkLifetimes;
        CollectRetainedLifetimes(frame, retained);
        ExpireNetworkOwners(retained, now);
        var capacityExceeded = RememberNetworkOwners(full, now);
        return frame with
        {
            CounterSessionId = _networkSessionId,
            Owners = RetainedNetworkOwners(retained),
            Quality = frame.Quality | (capacityExceeded
                ? ProcessNetworkQuality.CapacityExceeded | ProcessNetworkQuality.Incomplete
                : 0)
        };
    }

    private static void CollectRetainedLifetimes(ProcessNetworkFrame frame, HashSet<ProcessLifetimeIdentity> retained)
    {
        retained.Clear();
        var readings = frame.Processes;
        for (var i = 0; i < readings.Count; i++)
            retained.Add(readings[i].Identity);
        var flows = frame.Flows;
        for (var i = 0; i < flows.Count; i++)
            retained.Add(new ProcessLifetimeIdentity(flows[i].ProcessId, flows[i].CreationTicks,
                ProcessLifetimeIdentity.WindowsFileTime));
    }

    private void ExpireNetworkOwners(HashSet<ProcessLifetimeIdentity> retained, long now)
    {
        // Keep brief metadata for late ETW arrivals; lifetimes with observed totals retain their known path.
        // Dictionary allows Remove during enumeration since .NET Core 3.0.
        foreach (var pair in _networkOwners)
            if (!retained.Contains(pair.Key) && Stopwatch.GetElapsedTime(pair.Value.SeenAt, now).TotalSeconds > 30)
                _networkOwners.Remove(pair.Key);
    }

    private ProcessUsage[] RetainedNetworkOwners(HashSet<ProcessLifetimeIdentity> retained)
    {
        var owners = new ProcessUsage[retained.Count];
        var count = 0;
        foreach (var identity in retained)
            if (_networkOwners.TryGetValue(identity, out var owner))
                owners[count++] = owner.Process;
        if (count < owners.Length) Array.Resize(ref owners, count);
        return owners;
    }

    private bool RememberNetworkOwners(MonitorSample? full, long now)
    {
        var capacityExceeded = false;
        var processes = full?.Processes ?? [];
        for (var i = 0; i < processes.Count; i++)
        {
            var process = processes[i];
            // The optional Windows service cache is separate from source-owned native frames.
            if (process.LifetimeDomain != ProcessLifetimeIdentity.WindowsFileTime) continue;
            if (!TryRememberNetworkOwner(process, now)) capacityExceeded = true;
        }

        return capacityExceeded;
    }

    private bool TryRememberNetworkOwner(ProcessUsage process, long now)
    {
        var known = _networkOwners.TryGetValue(process.Identity, out var previous);
        if (!known && _networkOwners.Count >= 8192) return false;
        var metadata = process.ImagePath.Length == 0 && known && previous.Process.ImagePath.Length > 0
            ? previous.Process
            : process;
        _networkOwners[process.Identity] = (metadata, now);
        return true;
    }

    private IReadOnlyList<ProcessUsage> ConnectionOwners(NetworkConnectionsFrame? connections, MonitorSample? full,
        ProcessNetworkFrame? network)
    {
        var identities = _connectionOwnerLifetimes;
        var networkOwners = network?.Owners ?? [];
        CollectConnectionLifetimes(connections, networkOwners, identities);
        _nextConnectionOwners.Clear();
        if (identities.Count == 0)
        {
            (_connectionOwners, _nextConnectionOwners) = (_nextConnectionOwners, _connectionOwners);
            return [];
        }

        var owners = new ProcessUsage[identities.Count];
        // Removing each lifetime as it is emitted keeps its first observation, sampled processes first.
        var count = CopyConnectionOwners(full?.Processes ?? [], identities, owners, 0);
        count = CopyConnectionOwners(networkOwners, identities, owners, count);
        (_connectionOwners, _nextConnectionOwners) = (_nextConnectionOwners, _connectionOwners);
        if (count < owners.Length) Array.Resize(ref owners, count);
        return owners;
    }

    private static void CollectConnectionLifetimes(NetworkConnectionsFrame? connections,
        IReadOnlyList<ProcessUsage> networkOwners,
        HashSet<ProcessLifetimeIdentity> identities)
    {
        identities.Clear();
        var endpoints = connections?.Connections ?? [];
        for (var i = 0; i < endpoints.Count; i++)
            if (endpoints[i].ProcessCreationTicks is { } ticks)
                identities.Add(new ProcessLifetimeIdentity(endpoints[i].ProcessId, ticks,
                    endpoints[i].LifetimeDomain));
        for (var i = 0; i < networkOwners.Count; i++) identities.Add(networkOwners[i].Identity);
    }

    private int CopyConnectionOwners(IReadOnlyList<ProcessUsage> processes, HashSet<ProcessLifetimeIdentity> identities,
        ProcessUsage[] owners, int count)
    {
        for (var i = 0; i < processes.Count; i++)
        {
            var process = processes[i];
            if (!identities.Remove(process.Identity)) continue;
            // Reuse last tick's copy so retained captures share one owner per unchanged lifetime.
            var owner = _connectionOwners.TryGetValue(process.Identity, out var previous) &&
                        SameConnectionOwner(previous, process)
                ? previous
                : ConnectionOwner(process);
            _nextConnectionOwners[owner.Identity] = owner;
            owners[count++] = owner;
        }

        return count;
    }

    private static ProcessUsage ConnectionOwner(ProcessUsage process)
    {
        return new ProcessUsage(process.ProcessId, process.CreationTicks,
            process.Name, 0)
        {
            LifetimeDomain = process.LifetimeDomain, StartedAtUtc = process.StartedAtUtc, ImagePath = process.ImagePath,
            AppName = process.AppName, ProductName = process.ProductName, Publisher = process.Publisher,
            HasAppWindow = process.HasAppWindow, HasHadAppWindow = process.HasHadAppWindow
        };
    }

    /// <summary>Compares the fields <see cref="ConnectionOwner"/> copies; keep the two in step.</summary>
    private static bool SameConnectionOwner(ProcessUsage owner, ProcessUsage process)
    {
        return owner.Identity == process.Identity && owner.StartedAtUtc == process.StartedAtUtc && owner.Name == process.Name &&
               owner.ImagePath == process.ImagePath && owner.AppName == process.AppName &&
               owner.ProductName == process.ProductName && owner.Publisher == process.Publisher &&
               owner.HasAppWindow == process.HasAppWindow && owner.HasHadAppWindow == process.HasHadAppWindow;
    }

    /// <summary>A compacted capture, or a failed pass when <see cref="Sample"/> is null, awaiting the drain.</summary>
    private record Pending(
        long ObservedAt,
        MonitorSample? Sample,
        SamplingError? Error,
        MonitorSample? Full = null,
        ServiceFrame? Services = null,
        ProcessNetworkSnapshot? Network = null,
        Guid NetworkSessionId = default,
        NetworkConnectionsFrame? Connections = null,
        DateTimeOffset FailedAt = default,
        ProcessNetworkFrame? ObservedNetwork = null);

    // Keep timing metadata outside the ordinary pending-frame allocation.
    private sealed record MeasuredPending : Pending
    {
        public MeasuredPending(Pending pending, long generation, long attemptId, long enqueuedAt) : base(pending)
        {
            Generation = generation;
            AttemptId = attemptId;
            EnqueuedAt = enqueuedAt;
        }

        public long Generation { get; }
        public long AttemptId { get; }
        public long EnqueuedAt { get; }
    }
}
