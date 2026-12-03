

using System.Text.Json;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Bounded local protocol shared only by the Windows client and network service.</summary>
public static class NetworkServiceProtocol
{
    public const int Version = 1;
    public const string ServiceName = "WinMonNetworkMonitor";
    public const string PipeName = "WinMonNetworkMonitor.v1";
    public const int MaximumMessageBytes = 2 * 1024 * 1024;
    public const int MaximumRequestBytes = 4096;

    // Empty strings and single-digit numbers give a lower bound for each row's JSON size.
    private static readonly int MinimumProcessRowBytes =
        JsonSerializer.SerializeToUtf8Bytes(new ProcessNetworkReading(0, 0, 0, 0, 0, 0)).Length;
    private static readonly int MinimumFlowRowBytes =
        JsonSerializer.SerializeToUtf8Bytes(new ProcessNetworkFlowReading(0, 0, 0, "", "", 0, 0, 0, 0)).Length;

    public static string InstallDirectory => ProtectedServiceEndpoints.Network.InstallDirectory;

    internal static string InstalledExecutable => ProtectedServiceEndpoints.Network.InstalledServiceExecutable;

    public static Task WriteAsync<T>(Stream stream, T value, CancellationToken token) =>
        LocalServiceWire.WriteAsync(stream, value, token);

    public static async Task WriteSnapshotAsync(Stream stream, ProcessNetworkSnapshot snapshot,
        Func<ProcessNetworkSnapshot, ProcessNetworkSnapshot> fitSnapshot, CancellationToken token)
    {
        var minimumBytes = (long)MinimumProcessRowBytes * snapshot.Processes.Count +
                           (long)MinimumFlowRowBytes * snapshot.Flows.Count;
        var definitelyOversized = minimumBytes > MaximumMessageBytes;
        var response = new NetworkServiceResponse(Version, "ok", definitelyOversized ? fitSnapshot(snapshot) : snapshot);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(response);
        if (!definitelyOversized && bytes.Length > MaximumMessageBytes)
            bytes = JsonSerializer.SerializeToUtf8Bytes(response with { Snapshot = fitSnapshot(snapshot) });
        await LocalServiceWire.WritePayloadAsync(stream, bytes, token).ConfigureAwait(false);
    }

    public static Task<T> ReadAsync<T>(Stream stream, CancellationToken token,
        int maximumBytes = MaximumMessageBytes) => LocalServiceWire.ReadAsync<T>(stream, token, maximumBytes);
}
public sealed record NetworkServiceRequest(int Version, string Operation)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SupportsFlowCounterEpochs { get; init; }
}

public sealed record NetworkServiceResponse(int Version, string Status, ProcessNetworkSnapshot? Snapshot = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SupportsAllProcesses { get; init; }
}
