using System.Diagnostics;

namespace WinMon.NetworkService.Tests;

internal sealed class CollectorOwnershipState
{
    internal CollectorOwnershipState(EtwNetworkCollector collector, DateTime started, long offset = 100,
        int lifetimeLimit = 8192, bool attachLedger = true)
    {
        Collector = collector;
        Ledger = new(Stopwatch.Frequency, offset, lifetimeLimit);
        collector._sessionStartedUtc = started;
        collector._qpcOffset = offset;
        if (attachLedger) collector._ledger = Ledger;
    }

    internal EtwNetworkCollector Collector { get; }
    internal NetworkTrafficLedger Ledger { get; }
    internal int OwnerCount => Collector._owners.Count;
    internal int RejectedCount => Collector._rejectedUntil.Count;
    internal int RateGap => Collector._rateGapPending;

    internal CachedOwner? Cached(int pid)
    {
        return Collector._owners.TryGetValue(pid, out var value)
            ? new(value.CreationTicks, value.StartedQpc, value.ValidThroughQpc)
            : null;
    }

    internal RejectedOwner? Rejected(int pid)
    {
        return Collector._rejectedUntil.TryGetValue(pid, out var value)
            ? new(value.UntilQpc, value.Unknown, value.OtherOwnerCreationTicks)
            : null;
    }

    internal void End(int pid, long timestamp)
    {
        Ledger.End(pid, timestamp);
        Collector._owners.Remove(pid);
    }
}

internal sealed record CachedOwner(long CreationTicks, long StartedQpc, long ValidThroughQpc);

internal sealed record RejectedOwner(long UntilQpc, bool Unknown, long OtherOwnerCreationTicks);
