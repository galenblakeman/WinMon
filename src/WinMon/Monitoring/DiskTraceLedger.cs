using System.Diagnostics;
using MonCore.Monitoring;

namespace WinMon.Monitoring;

/// <summary>The part of a trace to report, in QPC ticks. Another thread closes it while the ETW consumer reads it.</summary>
internal sealed class DiskTraceWindow(long start, long end)
{
    private long _end = end;

    internal bool Contains(long timestamp) => timestamp >= start && timestamp <= Volatile.Read(ref _end);

    internal void Close(long timestamp) => Volatile.Write(ref _end, timestamp);
}

/// <summary>Pairs disk request starts with completions on the single ETW consumer thread.</summary>
internal sealed class DiskTraceLedger(uint disk, long offset, long length)
{
    private const int MaximumPending = 16_384;
    private const int MaximumOwners = 8_192;
    private readonly Dictionary<int, (ulong Key, long Started, Owner Owner)> _owners = [];
    private readonly Dictionary<ulong, Request> _requests = [];
    private readonly Dictionary<Owner, IncidentDiskProcess> _totals = [];
    private int _events, _operations, _boundaryOperations;
    private long _bytes, _lifetime;
    private bool _limitsReached;

    private sealed record Owner(int Pid, long Lifetime, string Name);

    private sealed record Request(Owner Owner, int Thread, long Timestamp, bool Write);

    internal bool Full => _events >= IncidentDiskTrace.MaximumEvents;
    internal TaskCompletionSource Limit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal void CountEvent()
    {
        if (Full || ++_events != IncidentDiskTrace.MaximumEvents) return;
        _limitsReached = true;
        Limit.TrySetResult();
    }

    internal void ProcessStarted(int pid, ulong key, string image, long timestamp, bool rundown)
    {
        if (Full || pid <= 0) return;
        if (_owners.TryGetValue(pid, out var prior))
        {
            if (rundown || prior.Started > timestamp || (key != 0 && prior.Key == key)) return;
            _owners.Remove(pid);
        }

        if (_owners.Count >= MaximumOwners)
        {
            _limitsReached = true;
            return;
        }

        var name = Path.GetFileName(image);
        if (name is not { Length: > 0 and <= 260 } ||
            name.Any(value => char.IsControl(value) || value is '/' or '\\' or ':'))
            name = "";
        if (name.Length > 0) _owners[pid] = (key, timestamp, new Owner(pid, ++_lifetime, name));
    }

    internal void ProcessStopped(int pid, ulong key, long timestamp)
    {
        if (!Full && _owners.TryGetValue(pid, out var owner) &&
            (key == 0 || owner.Key == key) && owner.Started <= timestamp)
            _owners.Remove(pid);
    }

    internal void Issued(ulong irp, int pid, int thread, long timestamp, bool write)
    {
        if (Full || irp == 0) return;
        _requests.Remove(irp);
        if (thread <= 0 || !_owners.TryGetValue(pid, out var owner) || owner.Started > timestamp) return;
        if (_requests.Count >= MaximumPending)
        {
            _limitsReached = true;
            return;
        }

        _requests[irp] = new(owner.Owner, thread, timestamp, write);
    }

    internal void Completed(ulong irp, int thread, uint physicalDisk, long byteOffset, int bytes, long timestamp,
        double elapsedMilliseconds, bool write)
    {
        if (Full) return;
        _requests.Remove(irp, out var request);
        if (physicalDisk != disk || bytes <= 0 || byteOffset < 0 || byteOffset > long.MaxValue - bytes) return;
        var end = byteOffset + bytes;
        if (end <= offset || byteOffset >= offset + length) return;
        if (byteOffset < offset || end > offset + length)
        {
            _boundaryOperations++;
            return;
        }

        _operations++;
        _bytes += bytes;
        if (request is not null)
            RecordAttributedCompletion(request, thread, bytes, timestamp, elapsedMilliseconds, write);
    }

    private void RecordAttributedCompletion(Request request, int thread, int bytes, long timestamp,
        double elapsedMilliseconds, bool write)
    {
        if (request.Write != write || request.Thread != thread || timestamp < request.Timestamp ||
            !double.IsFinite(elapsedMilliseconds) || elapsedMilliseconds < 0 ||
            Math.Abs(Stopwatch.GetElapsedTime(request.Timestamp, timestamp).TotalMilliseconds - elapsedMilliseconds) >
            2)
            return;

        if (!_totals.TryGetValue(request.Owner, out var total))
        {
            if (_totals.Count >= IncidentDiskTrace.MaximumRows)
            {
                _limitsReached = true;
                return;
            }

            total = new(request.Owner.Pid, request.Owner.Lifetime, request.Owner.Name, 0, 0, 0);
        }

        _totals[request.Owner] = total with
        {
            Operations = total.Operations + 1,
            ReadBytes = total.ReadBytes + (write ? 0 : bytes),
            WriteBytes = total.WriteBytes + (write ? bytes : 0)
        };
    }

    internal IncidentDiskTrace Finish(string volume, DateTimeOffset started, DateTimeOffset ended, long lost,
        bool shortened)
    {
        return new IncidentDiskTrace(volume,
            shortened ? IncidentDiskTraceStatus.Shortened : IncidentDiskTraceStatus.Recorded, started,
            ended,
            _operations, _bytes, _boundaryOperations, lost, _limitsReached,
            lost > 0
                ? []
                : _totals.Values.OrderByDescending(row => row.ReadBytes + row.WriteBytes)
                    .ThenBy(row => row.ProcessId).ThenBy(row => row.Lifetime).ToArray());
    }
}
