using System.Buffers.Binary;
using System.Diagnostics;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace WinMon.NetworkProbe;

internal sealed class NetworkCapture : IDisposable
{
    private readonly object _gate = new();
    private readonly TraceEventSession _session;
    private readonly int _workerId;
    private readonly long _workerCreationTicks;
    private readonly DateTime _workerStartedAtUtc;
    // Attributed worker bytes by protocol, IP family and direction.
    private readonly Dictionary<(bool Tcp, bool Ipv6, bool Send), long> _bytes = [];
    private readonly HashSet<(bool Tcp, bool Ipv6, bool Send)> _checkedPayloads = [];
    private Task? _consumer;
    private long _networkEvents;
    private long _unattributedWorkerEvents;
    private long _zeroSizeWorkerEvents;
    private long _unsupportedWorkerEvents;
    private long _payloadPidMismatches;
    private long _processStarts;
    private long _processStops;
    private bool _workerExited;
    private bool _disposed;

    internal NetworkCapture(int workerId, long creationTicks, DateTime startedAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(creationTicks);
        if (startedAtUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Timestamp must be UTC.", nameof(startedAtUtc));
        _workerId = workerId;
        _workerCreationTicks = creationTicks;
        _workerStartedAtUtc = startedAtUtc;
        SessionName = $"WinMon-NetworkProbe-{Environment.ProcessId}-{Guid.NewGuid():N}";
        _session = new TraceEventSession(SessionName,
            TraceEventSessionOptions.Create | TraceEventSessionOptions.NoRestartOnCreate)
        {
            StopOnDispose = true,
            BufferSizeMB = 16
        };
    }

    internal string SessionName { get; }
    internal bool SessionIsActive => _session.IsActive;

    internal void Start()
    {
        // Accessing Source starts a session, so enable the kernel provider before opening the consumer.
        _session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP |
                                      KernelTraceEventParser.Keywords.Process);
        var source = _session.Source;
        var kernel = source.Kernel;
        kernel.TcpIpSend += e => Add(e, e.size, true, false, true);
        kernel.TcpIpRecv += e => Add(e, e.size, true, false, false);
        kernel.TcpIpSendIPV6 += e => Add(e, e.size, true, true, true);
        kernel.TcpIpRecvIPV6 += e => Add(e, e.size, true, true, false);
        kernel.UdpIpSend += e => Add(e, e.size, false, false, true);
        kernel.UdpIpRecv += e => Add(e, e.size, false, false, false);
        kernel.UdpIpSendIPV6 += e => Add(e, e.size, false, true, true);
        kernel.UdpIpRecvIPV6 += e => Add(e, e.size, false, true, false);
        kernel.ProcessStart += e =>
        {
            if (e.ProcessID == _workerId) Interlocked.Increment(ref _processStarts);
        };
        kernel.ProcessStop += e =>
        {
            if (e.ProcessID != _workerId) return;
            Interlocked.Increment(ref _processStops);
            lock (_gate)
            {
                // A stop stamped before the worker started belongs to an earlier process with the same PID.
                if (e.TimeStamp.ToUniversalTime() >= _workerStartedAtUtc) _workerExited = true;
            }
        };
        _consumer = Task.Run(() => source.Process());
    }

    internal void Add(TraceEvent data, int size, bool tcp, bool ipv6, bool send)
    {
        Interlocked.Increment(ref _networkEvents);
        if (data.ProcessID != _workerId) return;
        lock (_gate)
        {
            if (data.Version < 1)
            {
                _unsupportedWorkerEvents++;
                return;
            }

            // Check the pinned parser's PID fixup against the documented payload, without retaining endpoints.
            if (_checkedPayloads.Add((tcp, ipv6, send)))
                if (data.EventDataLength < sizeof(int) ||
                    BinaryPrimitives.ReadInt32LittleEndian(data.EventData(null!, 0, 0, sizeof(int))) != data.ProcessID)
                    _payloadPidMismatches++;
            if (size == 0)
            {
                _zeroSizeWorkerEvents++;
                return;
            }

            // Bytes count only inside the worker's lifetime: after its start, before its exit.
            if (size < 0 || _workerExited || data.TimeStamp.ToUniversalTime() <= _workerStartedAtUtc)
            {
                _unattributedWorkerEvents++;
                return;
            }

            _bytes[(tcp, ipv6, send)] = checked(_bytes.GetValueOrDefault((tcp, ipv6, send)) + size);
        }
    }

    internal async Task SettleAsync(CancellationToken token)
    {
        _session.Flush();
        await Task.Delay(TimeSpan.FromSeconds(2), token);
        await EnsureConsumerRunningAsync("ETW consumer stopped before the capture completed.");
    }

    internal async Task<CaptureSnapshot> DrainBytesAsync(CaptureSnapshot before, bool tcp, bool ipv6,
        long expectedSent, long expectedReceived, CancellationToken token)
    {
        var sentTarget = Count(before, tcp, ipv6, true) + expectedSent;
        var receivedTarget = Count(before, tcp, ipv6, false) + expectedReceived;
        var started = Stopwatch.GetTimestamp();
        CaptureSnapshot snapshot;
        do
        {
            _session.Flush();
            await Task.Delay(250, token);
            await EnsureConsumerRunningAsync("ETW consumer stopped while draining workload bytes.");
            snapshot = Snapshot();
            if (ReachedByteTargets(snapshot, tcp, ipv6, sentTarget, receivedTarget)) return snapshot;
        } while (Stopwatch.GetElapsedTime(started).TotalSeconds < 10);

        return snapshot;
    }

    internal static bool ReachedByteTargets(CaptureSnapshot snapshot, bool tcp, bool ipv6, long sent, long received)
    {
        return Count(snapshot, tcp, ipv6, true) >= sent && Count(snapshot, tcp, ipv6, false) >= received;
    }

    private async Task EnsureConsumerRunningAsync(string message)
    {
        if (_consumer is not { IsCompleted: true } consumer) return;
        await consumer;
        throw new IOException(message);
    }

    internal static long Count(CaptureSnapshot snapshot, bool tcp, bool ipv6, bool send)
    {
        return snapshot.Rows.Where(row => row.Tcp == tcp && row.Ipv6 == ipv6 && row.Send == send).Sum(row => row.Bytes);
    }

    internal TraceLoss ReadLoss()
    {
        return TraceSessionStatistics.Read(SessionName);
    }

    internal CaptureSnapshot Snapshot()
    {
        return Snapshot(ReadLoss());
    }

    internal async Task<CaptureSnapshot> CompleteAsync(CancellationToken token)
    {
        var consumer = _consumer ?? throw new InvalidOperationException("ETW capture was not started.");
        await EnsureConsumerRunningAsync("ETW consumer stopped before the capture completed.");
        token.ThrowIfCancellationRequested();
        var loss = TraceSessionStatistics.StopAndRead(SessionName);
        _session.StopOnDispose = false;
        await consumer.WaitAsync(TimeSpan.FromSeconds(10), token);
        return Snapshot(loss);
    }

    internal CaptureSnapshot Snapshot(TraceLoss loss)
    {
        lock (_gate)
        {
            var rows = _bytes.Select(entry => new NetworkLedgerRow(_workerId, _workerCreationTicks, entry.Key.Tcp,
                entry.Key.Ipv6, entry.Key.Send, entry.Value)).ToArray();
            return new CaptureSnapshot(rows, loss.EventsLost,
                Interlocked.Read(ref _networkEvents), _unattributedWorkerEvents, _payloadPidMismatches,
                _checkedPayloads.Count, Interlocked.Read(ref _processStarts), Interlocked.Read(ref _processStops),
                _zeroSizeWorkerEvents, _unsupportedWorkerEvents, loss.RealTimeBuffersLost);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.Dispose();
        // StopTrace drains the consumer; never leave its exception unobserved.
        if (_consumer is not null && !_consumer.Wait(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("ETW consumer did not stop within ten seconds.");
    }
}

internal sealed record CaptureSnapshot(
    IReadOnlyList<NetworkLedgerRow> Rows,
    long EventsLost,
    long NetworkEvents,
    long UnattributedWorkerEvents,
    long PayloadPidMismatches,
    int PayloadKindsChecked,
    long WorkerStarts,
    long WorkerStops,
    long ZeroSizeWorkerEvents,
    long UnsupportedWorkerEvents,
    long RealTimeBuffersLost);

internal sealed record NetworkLedgerRow(int ProcessId, long CreationTicks, bool Tcp, bool Ipv6, bool Send, long Bytes);
