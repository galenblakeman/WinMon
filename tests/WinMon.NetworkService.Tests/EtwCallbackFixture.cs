using System.Diagnostics;
using System.Net;
using Microsoft.Diagnostics.Tracing;
using MonCore.Monitoring;
using Kind = WinMon.NetworkService.EtwNetworkCollector.CollectorEventKind;

namespace WinMon.NetworkService.Tests;

internal sealed class EtwCallbackFixture : IAsyncDisposable
{
    internal EtwCallbackFixture() : this(new EtwNetworkCollector(["S-1-5-21-1-2-3-1001"]))
    {
    }

    internal EtwCallbackFixture(EtwNetworkCollector collector)
    {
        Collector = collector;
        Collector._qpcOffset = 17;
    }

    internal EtwNetworkCollector Collector { get; }
    internal int Count => Collector._events.Reader.Count;
    internal long Dropped => Collector._droppedEvents;
    internal int RateGap => Collector._rateGapPending;
    internal int Ambiguous => Collector._flowAmbiguous;

    internal long Offset
    {
        set => Collector._qpcOffset = value;
    }

    internal static long TwoSeconds => 17 + 2 * Stopwatch.Frequency;

    internal void Packet(TraceEvent data, int bytes, bool send, TransportProtocol protocol, IPAddress source,
        int sourcePort, IPAddress destination, int destinationPort)
    {
        Collector.Enqueue(data, bytes, send, protocol, source, sourcePort, destination, destinationPort);
    }

    internal void Lifecycle(bool start, int pid, long timestamp)
    {
        Collector.Enqueue(new(start ? Kind.Start : Kind.Stop, pid, timestamp, 0, false));
    }

    internal void Network(int pid, long timestamp, int bytes, bool send, TransportProtocol? protocol = null,
        IPAddress? local = null, int localPort = 0, IPAddress? remote = null, int remotePort = 0)
    {
        Collector.Enqueue(new(Kind.Network, pid, timestamp, bytes, send, protocol, local, localPort, remote,
            remotePort));
    }

    internal void Batch()
    {
        Collector.ProcessBatch();
    }

    internal Task Consume()
    {
        return Collector.ConsumeAsync();
    }

    internal void Cancel()
    {
        Collector._stop.Cancel();
    }

    internal bool Complete(Exception? error = null)
    {
        return Collector._events.Writer.TryComplete(error);
    }

    internal QueuedPacket? Take()
    {
        if (!Collector._events.Reader.TryRead(out var item)) return null;
        return new(item.Kind.ToString(), item.ProcessId, item.EventQpc, item.Bytes, item.Send, item.Protocol,
            item.LocalAddress, item.LocalPort, item.RemoteAddress, item.RemotePort);
    }

    public ValueTask DisposeAsync()
    {
        return Collector.DisposeAsync();
    }
}

internal sealed record QueuedPacket(
    string Kind,
    int Pid,
    long Qpc,
    int Bytes,
    bool Send,
    TransportProtocol? Protocol,
    IPAddress? Local,
    int LocalPort,
    IPAddress? Remote,
    int RemotePort);
