using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>One endpoint associated with a process. It contains no transfer counters.</summary>
public sealed record NetworkConnection(
    int ProcessId,
    long? ProcessCreationTicks,
    TransportProtocol Protocol,
    IPEndPoint LocalEndpoint,
    IPEndPoint? RemoteEndpoint = null,
    TcpState? State = null)
{
    /// <summary>The domain of the opaque start token; existing Windows callers retain their default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ProcessLifetimeDomain LifetimeDomain { get; init; } = ProcessLifetimeDomain.WindowsFileTime;
    [JsonIgnore]
    public ProcessLifetimeIdentity? Identity => ProcessCreationTicks is { } token
        ? new(ProcessId, token, LifetimeDomain) : null;
}

/// <summary>The transport protocol represented by a <see cref="NetworkConnection"/>.</summary>
public enum TransportProtocol
{
    Tcp,
    Udp
}

/// <summary>Result for one address family so callers can distinguish an empty table from an unavailable table.</summary>
public sealed record NetworkAddressFamilyStatus(bool Available, int? ErrorCode = null)
{
    public static NetworkAddressFamilyStatus Success { get; } = new(true);
}

/// <summary>Read-only process endpoint observations from the operating system.</summary>
public sealed record NetworkConnectionsFrame(
    IReadOnlyList<NetworkConnection> Connections,
    NetworkAddressFamilyStatus Ipv4,
    NetworkAddressFamilyStatus Ipv6)
{
    public ProcessLifetimeDomain LifetimeDomain { get; init; } = ProcessLifetimeIdentity.WindowsFileTime;
    /// <summary>Unrebased local Stopwatch timestamp of observation completion; zero when unavailable.</summary>
    public long ObservedMonotonicTimestamp { get; init; }
    public bool Incomplete { get; init; }
    public int UnavailableProcesses { get; init; }
    public int UnavailableSockets { get; init; }
    public bool LimitReached { get; init; }
    public bool Available => Ipv4.Available || Ipv6.Available;
    public bool PartiallyAvailable => Available && (!Ipv4.Available || !Ipv6.Available || Incomplete || LimitReached);
}
