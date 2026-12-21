// These tasks must start even during cancellation; the worker or bounded shutdown owns cancellation.
// ReSharper disable MethodSupportsCancellation
// Close handles and cancel callbacks synchronously before releasing ownership or continuing shutdown.
// ReSharper disable MethodHasAsyncOverload

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using MonCore.Monitoring;

namespace WinMon.NetworkService;

/// <summary>Owns a private kernel ETW session and keeps its callbacks free of native process I/O.</summary>
internal sealed class EtwNetworkCollector : INetworkCollector
{
    // A 16 MiB ETW flush can arrive as a burst; endpoint-aware events are bounded by count.
    private const int MaximumEvents = 262_144;

    private const int MaximumOwners = 8_192;

    // Events processed per lock hold, so a burst cannot delay a snapshot request for long.
    private const int BatchSize = 4_096;
    private readonly object _gate = new();
    private readonly HashSet<string> _allowedSids;

    private readonly IProcessOwnerProbe _processOwners;

    // Null keeps production QPC reads on the original hot path, without virtual dispatch per packet.
    private readonly TimeProvider? _timeProvider;
    private readonly Func<int>? _readEventsLost;

    private readonly Channel<CollectorEvent> _events = Channel.CreateBounded<CollectorEvent>(
        new BoundedChannelOptions(MaximumEvents)
        {
            // With Wait, TryWrite reports the rejected item rather than silently dropping it.
            FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = false
        });

    // Twice the flow cap covers both ends of every tracked flow; read and written only under _gate.
    private const int MaximumEndpointTexts = 16_384;
    private readonly Dictionary<(IPAddress Address, int Port), string> _endpointTexts = [];
    private readonly Dictionary<int, OwnerCache> _owners = [];
    private readonly Dictionary<int, RejectedOwner> _rejectedUntil = [];
    private readonly CancellationTokenSource _stop = new();
    private TraceEventSession? _session;
    private NetworkTrafficLedger? _ledger;
    private Task? _consumer;
    private Task? _worker;
    private ETWTraceEventSource? _source;
    private DateTime _sessionStartedUtc;
    private long _qpcOffset;
    private int _started;
    private int _disposed;
    private int _failure;
    private long _droppedEvents;
    private long _observedDroppedEvents;
    private int _rateGapPending;
    private int _coverageReasons;
    private int _flowAmbiguous;
    private long _allProcessesSince = long.MaxValue;
    private bool _hasCollectedAllProcesses;

    internal EtwNetworkCollector(IReadOnlyCollection<string> allowedSids) : this(allowedSids,
        NativeProcessOwners.Instance)
    {
    }

    internal EtwNetworkCollector(IReadOnlyCollection<string> allowedSids, IProcessOwnerProbe processOwners)
        : this(allowedSids, processOwners, TimeProvider.System)
    {
    }

    internal EtwNetworkCollector(IReadOnlyCollection<string> allowedSids, IProcessOwnerProbe processOwners,
        TimeProvider timeProvider, Func<int>? readEventsLost = null)
    {
        ArgumentNullException.ThrowIfNull(allowedSids);
        _allowedSids = new HashSet<string>(allowedSids.Where(sid => !string.IsNullOrWhiteSpace(sid)),
            StringComparer.Ordinal);
        if (_allowedSids.Count == 0)
            throw new ArgumentException("At least one provisioned SID is required.", nameof(allowedSids));
        _processOwners = processOwners;
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (timeProvider.TimestampFrequency != Stopwatch.Frequency)
            throw new ArgumentException("The collector clock must use Stopwatch timestamp units.",
                nameof(timeProvider));
        _timeProvider = ReferenceEquals(timeProvider, TimeProvider.System) ? null : timeProvider;
        _readEventsLost = readEventsLost;
    }

    internal string? SessionName { get; private set; }
    public ProcessNetworkFailure Failure => (ProcessNetworkFailure)Volatile.Read(ref _failure);
    public bool Failed => Failure != ProcessNetworkFailure.None;

    internal ProcessNetworkIncompleteReason CoverageReasons =>
        (ProcessNetworkIncompleteReason)Volatile.Read(ref _coverageReasons);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (Volatile.Read(ref _started) != 0) return Task.CompletedTask;
            try
            {
                SessionName = $"WinMonNetworkMonitor-{Environment.ProcessId}-{Guid.NewGuid():N}";
                _session = new TraceEventSession(SessionName,
                        TraceEventSessionOptions.Create | TraceEventSessionOptions.NoRestartOnCreate)
                    { StopOnDispose = true, BufferSizeMB = 16 };
                _session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP |
                                              KernelTraceEventParser.Keywords.Process);
                _source = _session.Source;

                // TraceEvent's QPC conversion APIs are not public in 3.1.23. Freeze one UTC/QPC
                // calibration; all following values share Stopwatch's monotonic clock domain.
                _sessionStartedUtc = _source.SessionStartTime.ToUniversalTime();
                var calibrationUtc = UtcNow();
                var calibrationQpc = Timestamp();
                _qpcOffset = checked(calibrationQpc - ToTicks(calibrationUtc - _sessionStartedUtc));
                _ledger = new NetworkTrafficLedger(Stopwatch.Frequency, _qpcOffset, MaximumOwners);
                RegisterCallbacks(_source.Kernel);
                _worker = Task.Run(ConsumeAsync);
                _consumer = Task.Run(() =>
                {
                    try
                    {
                        _source.Process();
                    }
                    catch
                    {
                        SignalFailure(ProcessNetworkFailure.TraceConsumer);
                        throw;
                    }
                    finally
                    {
                        if (!_stop.IsCancellationRequested) SignalFailure(ProcessNetworkFailure.TraceStopped);
                        _events.Writer.TryComplete();
                    }
                });
                Seed();
                Volatile.Write(ref _started, 1);
            }
            catch
            {
                SignalFailure(ProcessNetworkFailure.Startup);
                _session?.Dispose();
                throw;
            }
        }

        return Task.CompletedTask;
    }

    public ProcessNetworkSnapshot Snapshot(string ownerSid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerSid);
        return ReadSnapshot(ownerSid);
    }

    public ProcessNetworkSnapshot SnapshotAllProcesses()
    {
        return ReadSnapshot(null);
    }

    public void SetCollectAllProcesses(bool enabled)
    {
        lock (_gate)
        {
            if (enabled == (_allProcessesSince != long.MaxValue)) return;
            _allProcessesSince = enabled ? Timestamp() : long.MaxValue;
            _hasCollectedAllProcesses |= enabled;
            _rejectedUntil.Clear();
        }
    }

    private ProcessNetworkSnapshot ReadSnapshot(string? ownerSid)
    {
        lock (_gate)
        {
            if (Failed || _ledger is null || _source is null) return Unavailable();
            var now = Timestamp();
            DrainPendingQuality(now);
            var snapshot = (ownerSid is null
                    ? _ledger.SnapshotAllProcesses(now, _allProcessesSince)
                    : _ledger.Snapshot(ownerSid, now)) with
                {
                    DroppedEvents = Interlocked.Read(ref _droppedEvents)
                };
            if (CoverageReasons != ProcessNetworkIncompleteReason.None)
                snapshot = snapshot with
                {
                    Quality = snapshot.Quality | ProcessNetworkQuality.Incomplete,
                    FlowQuality = snapshot.FlowQuality | ProcessNetworkQuality.Incomplete,
                    IncompleteReasons = snapshot.IncompleteReasons | CoverageReasons
                };
            if (Volatile.Read(ref _flowAmbiguous) != 0)
                snapshot = snapshot with { FlowQuality = snapshot.FlowQuality | ProcessNetworkQuality.Incomplete };
            return Failed
                ? snapshot with { Quality = snapshot.Quality | ProcessNetworkQuality.Unavailable, Failure = Failure }
                : snapshot;
        }
    }

    private void RegisterCallbacks(KernelTraceEventParser kernel)
    {
        kernel.TcpIpSend += data => Enqueue(data, data.size, true, TransportProtocol.Tcp, data.saddr, data.sport,
            data.daddr, data.dport);
        kernel.TcpIpRecv += data => Enqueue(data, data.size, false, TransportProtocol.Tcp, data.saddr, data.sport,
            data.daddr, data.dport);
        kernel.TcpIpSendIPV6 += data => Enqueue(data, data.size, true, TransportProtocol.Tcp, data.saddr, data.sport,
            data.daddr, data.dport);
        kernel.TcpIpRecvIPV6 += data => Enqueue(data, data.size, false, TransportProtocol.Tcp, data.saddr, data.sport,
            data.daddr, data.dport);
        kernel.UdpIpSend += data => Enqueue(data, data.size, true, TransportProtocol.Udp, data.saddr, data.sport,
            data.daddr, data.dport);
        kernel.UdpIpRecv += data => Enqueue(data, data.size, false, TransportProtocol.Udp, data.saddr, data.sport,
            data.daddr, data.dport);
        kernel.UdpIpSendIPV6 += data => Enqueue(data, data.size, true, TransportProtocol.Udp, data.saddr, data.sport,
            data.daddr, data.dport);
        kernel.UdpIpRecvIPV6 += data => Enqueue(data, data.size, false, TransportProtocol.Udp, data.saddr, data.sport,
            data.daddr, data.dport);
        kernel.ProcessStart += data => Enqueue(new(CollectorEventKind.Start, data.ProcessID, EventQpc(data), 0, false));
        kernel.ProcessStop += data => Enqueue(new(CollectorEventKind.Stop, data.ProcessID, EventQpc(data), 0, false));
    }

    private void Enqueue(TraceEvent data, int bytes, bool send, TransportProtocol protocol, IPAddress source,
        int sourcePort, IPAddress destination, int destinationPort)
    {
        if (data.Version < 1 || data.ProcessID <= 0 || bytes < 0 || sourcePort is < 0 or > ushort.MaxValue ||
            destinationPort is < 0 or > ushort.MaxValue)
        {
            SignalIncomplete(ProcessNetworkIncompleteReason.InvalidEvent, true);
            return;
        }

        if (bytes == 0) return;
        if ((source.IsIPv6LinkLocal && source.ScopeId == 0) ||
            (destination.IsIPv6LinkLocal && destination.ScopeId == 0))
        {
            // Kernel ETW has no interface scope here, so never merge link-local peers from different interfaces.
            Interlocked.Exchange(ref _flowAmbiguous, 1);
            Enqueue(new(CollectorEventKind.Network, data.ProcessID, EventQpc(data), bytes, send));
            return;
        }

        // ETW uses source/destination orientation; normalize every flow as local/remote.
        if (!send)
        {
            (source, destination) = (destination, source);
            (sourcePort, destinationPort) = (destinationPort, sourcePort);
        }

        Enqueue(new(CollectorEventKind.Network, data.ProcessID, EventQpc(data), bytes, send, protocol,
            source, sourcePort, destination, destinationPort));
    }

    /// <summary>Formats an endpoint once; every packet of a flow repeats it, and TraceEvent supplies a new address each time.</summary>
    private string EndpointText(IPAddress address, int port)
    {
        if (_endpointTexts.TryGetValue((address, port), out var text)) return text;
        if (_endpointTexts.Count >= MaximumEndpointTexts) _endpointTexts.Clear();
        return _endpointTexts[(address, port)] = Endpoint(address, port);
    }

    private static string Endpoint(IPAddress address, int port)
    {
        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{address}]:{port}"
            : $"{address}:{port}";
    }

    private void Enqueue(CollectorEvent item)
    {
        if (_events.Writer.TryWrite(item)) return;
        Interlocked.Increment(ref _droppedEvents);
        SignalIncomplete(ProcessNetworkIncompleteReason.QueueOverflow, true);
    }

    private async Task ConsumeAsync()
    {
        try
        {
            var nextReconcile = Timestamp();
            Task<bool>? ready = null;
            Task? timeout = null;
            while (!_stop.IsCancellationRequested)
            {
                ready ??= _events.Reader.WaitToReadAsync(_stop.Token).AsTask();
                // Reuse the pending timer: a fresh one per wake piles up timers under heavy traffic.
                timeout ??= Task.Delay(TimeSpan.FromSeconds(1), _timeProvider ?? TimeProvider.System, _stop.Token);
                var completed = await Task.WhenAny(ready, timeout).ConfigureAwait(false);
                if (completed == timeout)
                {
                    timeout = null;
                }
                else
                {
                    if (!await ready.ConfigureAwait(false)) break;
                    ready = null;
                    // Return to cancellation and the maintenance deadline even if producers keep the queue full.
                    ProcessBatch();
                }

                var now = Timestamp();
                if (now >= nextReconcile)
                {
                    Reconcile();
                    nextReconcile = checked(Timestamp() + Stopwatch.Frequency);
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch
        {
            SignalFailure(ProcessNetworkFailure.EventConsumer);
        }
    }

    /// <summary>Processes up to one batch under a single lock hold; returns whether the queue may hold more.</summary>
    private bool ProcessBatch()
    {
        lock (_gate)
        {
            if (_ledger is not { } ledger) return false;
            for (var count = 0; count < BatchSize; count++)
            {
                if (!_events.Reader.TryRead(out var item)) return false;
                Process(item, ledger);
            }

            return true;
        }
    }

    private void Process(CollectorEvent item, NetworkTrafficLedger ledger)
    {
        DrainPendingQuality(Timestamp());
        if (item.EventQpc < ledger.EarliestEventQpc) return;
        switch (item.Kind)
        {
            case CollectorEventKind.Start:
                ResolveAndRegister(item.ProcessId, item.EventQpc, Timestamp(), false);
                break;
            case CollectorEventKind.Stop:
                if (_owners.TryGetValue(item.ProcessId, out var current) && item.EventQpc > current.StartedQpc)
                {
                    if (current.VerificationPending)
                    {
                        EndInferredLifetime(item.ProcessId, item.EventQpc);
                    }
                    else
                    {
                        ledger.End(item.ProcessId, item.EventQpc);
                        _owners.Remove(item.ProcessId);
                    }
                }

                break;
            case CollectorEventKind.Network:
                var verifiedQpc = Timestamp(); // taken before native ownership I/O
                if (EnsureKnown(item.ProcessId, item.EventQpc, verifiedQpc))
                    ledger.Add(item.ProcessId, item.EventQpc, verifiedQpc, item.Send, item.Bytes, item.Protocol,
                        item.LocalAddress is { } local ? EndpointText(local, item.LocalPort) : "",
                        item.RemoteAddress is { } remote ? EndpointText(remote, item.RemotePort) : "",
                        _hasCollectedAllProcesses ? _allowedSids : null, _allProcessesSince);
                break;
        }
    }

    private bool EnsureKnown(int processId, long eventQpc, long verifiedQpc)
    {
        // A closed lifetime is safe for a delayed packet even when the PID has been reused.
        if (_ledger!.HasExitedLifetime(processId, eventQpc)) return true;
        if (_owners.TryGetValue(processId, out var cached) && eventQpc > cached.StartedQpc &&
            (eventQpc < cached.ValidThroughQpc || (!cached.VerificationPending && eventQpc == cached.ValidThroughQpc)))
            return true;
        if (_rejectedUntil.TryGetValue(processId, out var rejected))
        {
            // The known foreign identity cannot explain a packet from before its lifetime.
            if (rejected.OtherOwnerCreationTicks != 0 &&
                eventQpc <= ToSessionQpc(DateTime.FromFileTimeUtc(rejected.OtherOwnerCreationTicks)))
            {
                SignalIncomplete(ProcessNetworkIncompleteReason.AmbiguousLifetime);
                return false;
            }

            if (verifiedQpc <= rejected.UntilQpc)
            {
                if (rejected.Unknown) SignalIncomplete(ProcessNetworkIncompleteReason.OwnershipUnavailable);
                return false;
            }

            // Another account's process keeps its owner, so only PID reuse can change the verdict.
            if (rejected.OtherOwnerCreationTicks != 0 &&
                _processOwners.ReadCreation(processId, out var creation) == ProcessCreationStatus.Running &&
                creation == rejected.OtherOwnerCreationTicks)
            {
                _rejectedUntil[processId] = rejected with { UntilQpc = checked(verifiedQpc + Stopwatch.Frequency) };
                return false;
            }
        }

        return ResolveAndRegister(processId, eventQpc, verifiedQpc, true);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryRefreshKnownOwner(int processId, long eventQpc, long verifiedQpc)
    {
        // A process's token user never changes, so a known lifetime only needs its creation time rechecked.
        if (_ledger is not null && _owners.TryGetValue(processId, out var known) && eventQpc > known.StartedQpc &&
            _processOwners.ReadCreation(processId, out var knownCreation) == ProcessCreationStatus.Running &&
            knownCreation == known.CreationTicks)
        {
            RefreshOwner(processId, known, verifiedQpc);
            return true;
        }

        return false;
    }

    internal bool ResolveAndRegister(int processId, long eventQpc, long verifiedQpc, bool observedTraffic)
    {
        if (TryRefreshKnownOwner(processId, eventQpc, verifiedQpc)) return true;
        if (_ledger is null || !_processOwners.TryRead(processId, out var owner))
        {
            if (_owners.TryGetValue(processId, out var cached))
                _owners[processId] = cached with { VerificationPending = true };
            Reject(processId, verifiedQpc, true);
            var retained = _ledger?.HasExitedLifetime(processId, eventQpc) == true;
            // A failed startup/process probe is not evidence that any traffic was missed.
            if (observedTraffic && !retained) SignalIncomplete(ProcessNetworkIncompleteReason.OwnershipUnavailable);
            return retained;
        }

        var createdQpc = ToSessionQpc(DateTime.FromFileTimeUtc(owner.CreationTicks));
        var mayCollectOwner = eventQpc >= _allProcessesSince || _allowedSids.Contains(owner.Sid);
        if (!mayCollectOwner && _allProcessesSince == long.MaxValue)
            Reject(processId, verifiedQpc, otherOwnerCreationTicks: owner.CreationTicks);

        // Fresh owner evidence invalidates older rejections even when this event is too early.
        if (eventQpc <= createdQpc)
        {
            if (mayCollectOwner) _rejectedUntil.Remove(processId);
            var retained = _ledger.HasExitedLifetime(processId, eventQpc);
            if (observedTraffic && !retained) SignalIncomplete(ProcessNetworkIncompleteReason.AmbiguousLifetime);
            return retained;
        }

        if (!mayCollectOwner)
            return _ledger.HasExitedLifetime(processId, eventQpc);

        if (_owners.TryGetValue(processId, out var previous))
        {
            if (previous.CreationTicks == owner.CreationTicks)
            {
                RefreshOwner(processId, previous, verifiedQpc);
                return true;
            }

            EndInferredLifetime(processId, createdQpc);
        }

        if (_owners.Count >= MaximumOwners)
        {
            // Never evict an active ledger lifetime: a later packet would then fail duplicate
            // registration and permanently lose that process until service restart.
            SignalIncomplete(ProcessNetworkIncompleteReason.CapacityExceeded);
            return _ledger.HasExitedLifetime(processId, eventQpc);
        }

        if (!_ledger.Register(processId, owner.CreationTicks, owner.Sid, createdQpc, owner.ImagePath))
            return _ledger.HasExitedLifetime(processId, eventQpc);
        _owners[processId] = new(owner.CreationTicks, createdQpc, verifiedQpc);
        _rejectedUntil.Remove(processId);
        return eventQpc > createdQpc;
    }

    private void Reject(int processId, long verifiedQpc, bool unknown = false, long otherOwnerCreationTicks = 0)
    {
        if (_rejectedUntil.Count >= MaximumOwners && !_rejectedUntil.ContainsKey(processId))
            _rejectedUntil.Remove(_rejectedUntil.MinBy(pair => pair.Value.UntilQpc).Key);
        _rejectedUntil[processId] = new(checked(verifiedQpc + Stopwatch.Frequency), unknown, otherOwnerCreationTicks);
    }

    private void EndInferredLifetime(int processId, long observedEndQpc)
    {
        // A failed probe or a successor's creation time cannot prove when this lifetime ended:
        // missed lifecycle events may hide another account's intervening use of the same PID.
        var verifiedThrough = _owners[processId].ValidThroughQpc;
        _ledger!.End(processId, Math.Min(observedEndQpc, verifiedThrough));
        _owners.Remove(processId);
        if (observedEndQpc > verifiedThrough)
            SignalIncomplete(ProcessNetworkIncompleteReason.AmbiguousLifetime);
    }

    private void RefreshOwner(int processId, OwnerCache owner, long verifiedQpc)
    {
        _owners[processId] = owner with { ValidThroughQpc = verifiedQpc, VerificationPending = false };
        if (owner.VerificationPending) _rejectedUntil.Remove(processId);
    }

    private void Reconcile()
    {
        lock (_gate)
        {
            if (_ledger is null) return;
            // Bracket UTC after acquiring the lock so contention or preemption cannot look like clock drift.
            var nowQpc = Timestamp();
            var utcNow = UtcNow();
            var sampledThroughQpc = Timestamp();
            if (!IsClockCalibrationValid(_sessionStartedUtc, _qpcOffset, Stopwatch.Frequency, nowQpc, utcNow,
                    sampledThroughQpc))
            {
                SignalFailure(ProcessNetworkFailure.ClockDiscontinuity);
                return;
            }

            DrainPendingQuality(nowQpc);
            // TraceEvent exposes the Windows unsigned loss counter as an int.
            var lost = unchecked((uint)(_readEventsLost?.Invoke() ?? _session?.EventsLost ?? 0));
            if (_ledger.ReportLoss(lost, nowQpc))
            {
                _owners.Clear();
                _rejectedUntil.Clear();
            }

            foreach (var processId in _owners.Keys.ToArray())
            {
                var status = _processOwners.ReadCreation(processId, out var creationTicks);
                if (status == ProcessCreationStatus.Gone)
                {
                    EndInferredLifetime(processId, nowQpc);
                    continue;
                }

                var owner = _owners[processId];
                if (status == ProcessCreationStatus.Unknown)
                {
                    // A query error leaves the lifetime open for re-verification at the old trusted boundary.
                    _owners[processId] = owner with { VerificationPending = true };
                    if (nowQpc > owner.ValidThroughQpc)
                        SignalIncomplete(ProcessNetworkIncompleteReason.AmbiguousLifetime);
                    continue;
                }

                var createdQpc = ToSessionQpc(DateTime.FromFileTimeUtc(creationTicks));
                if (owner.CreationTicks == creationTicks)
                {
                    RefreshOwner(processId, owner, nowQpc);
                    continue;
                }

                EndInferredLifetime(processId, createdQpc);
                ResolveAndRegister(processId, nowQpc, nowQpc, false);
            }
        }
    }

    private void Seed()
    {
        foreach (var process in System.Diagnostics.Process.GetProcesses())
            try
            {
                Enqueue(new(CollectorEventKind.Start, process.Id, Timestamp(), 0, false));
            }
            finally
            {
                process.Dispose();
            }
    }

    private long Timestamp()
    {
        return _timeProvider is { } clock ? clock.GetTimestamp() : Stopwatch.GetTimestamp();
    }

    private DateTime UtcNow()
    {
        return _timeProvider?.GetUtcNow().UtcDateTime ?? DateTime.UtcNow;
    }

    private long EventQpc(TraceEvent data)
    {
        return checked(_qpcOffset + ToTicks(TimeSpan.FromMilliseconds(data.TimeStampRelativeMSec)));
    }

    private long ToSessionQpc(DateTime utc)
    {
        return checked(_qpcOffset + ToTicks(utc.ToUniversalTime() - _sessionStartedUtc));
    }

    private static long ToTicks(TimeSpan elapsed)
    {
        return elapsed <= TimeSpan.Zero ? 0 : checked((long)Math.Round(elapsed.TotalSeconds * Stopwatch.Frequency));
    }

    // A protected or already-exited unrelated PID makes the totals provisional, but does not
    // invalidate a rate window for a process whose complete packet stream was captured.
    private void SignalIncomplete(ProcessNetworkIncompleteReason reason, bool rateGap = false)
    {
        Interlocked.Or(ref _coverageReasons, (int)reason);
        if (rateGap) Interlocked.Exchange(ref _rateGapPending, 1);
    }

    private void DrainPendingQuality(long nowQpc)
    {
        var dropped = Interlocked.Read(ref _droppedEvents);
        if (Interlocked.Exchange(ref _rateGapPending, 0) != 0 || dropped != _observedDroppedEvents)
        {
            _ledger!.MarkIncomplete(nowQpc, CoverageReasons);
            _observedDroppedEvents = dropped;
        }
    }

    internal static bool IsClockCalibrationValid(DateTime sessionStartedUtc, long qpcOffset, long frequency,
        long nowQpc,
        DateTime utcNow, long? sampledThroughQpc = null)
    {
        var after = sampledThroughQpc ?? nowQpc;
        if (frequency <= 0 || nowQpc < qpcOffset || after < nowQpc) return false;
        var actualSeconds = (utcNow.ToUniversalTime() - sessionStartedUtc.ToUniversalTime()).TotalSeconds;
        var earliestSeconds = ((double)nowQpc - qpcOffset) / frequency;
        var latestSeconds = ((double)after - qpcOffset) / frequency;
        return actualSeconds >= earliestSeconds - 1 && actualSeconds <= latestSeconds + 1;
    }

    internal void SignalFailure(ProcessNetworkFailure failure)
    {
        if (failure == ProcessNetworkFailure.None || !Enum.IsDefined(failure))
            throw new ArgumentOutOfRangeException(nameof(failure));
        if (Interlocked.CompareExchange(ref _failure, (int)failure, 0) == 0)
            Trace.TraceError("Network.CollectorFailed reason={0}", failure);
        SignalIncomplete(ProcessNetworkIncompleteReason.None, true);
    }

    private ProcessNetworkSnapshot Unavailable()
    {
        return new ProcessNetworkSnapshot(Guid.Empty, 0, 0, Stopwatch.Frequency, 0, 0,
                ProcessNetworkQuality.Unavailable, 0, 0, [])
            { Failure = Failure };
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _session?.Dispose();
        _events.Writer.TryComplete();
        try
        {
            await AwaitBounded(_consumer).ConfigureAwait(false);
            await AwaitBounded(_worker).ConfigureAwait(false);
        }
        catch
        {
            SignalFailure(ProcessNetworkFailure.Shutdown);
        }
        finally
        {
            _session?.Dispose();
            _stop.Dispose();
        }
    }

    private static Task AwaitBounded(Task? task)
    {
        return task is null ? Task.CompletedTask : task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    internal interface IProcessOwnerProbe
    {
        ProcessCreationStatus ReadCreation(int processId, out long creationTicks);
        bool TryRead(int processId, out ProcessOwner owner);
    }

    private sealed class NativeProcessOwners : IProcessOwnerProbe
    {
        internal static NativeProcessOwners Instance { get; } = new();

        public ProcessCreationStatus ReadCreation(int processId, out long creationTicks)
        {
            return ProcessOwnerProbe.ReadCreation(processId, out creationTicks);
        }

        public bool TryRead(int processId, out ProcessOwner owner)
        {
            return ProcessOwnerProbe.TryRead(processId, out owner);
        }
    }

    private enum CollectorEventKind
    {
        Start,
        Stop,
        Network
    }

    private readonly record struct CollectorEvent(
        CollectorEventKind Kind,
        int ProcessId,
        long EventQpc,
        int Bytes,
        bool Send,
        TransportProtocol? Protocol = null,
        IPAddress? LocalAddress = null,
        int LocalPort = 0,
        IPAddress? RemoteAddress = null,
        int RemotePort = 0);

    private readonly record struct OwnerCache(
        long CreationTicks,
        long StartedQpc,
        long ValidThroughQpc,
        bool VerificationPending = false);

    private readonly record struct RejectedOwner(long UntilQpc, bool Unknown, long OtherOwnerCreationTicks);
}