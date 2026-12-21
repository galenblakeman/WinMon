// Close handles and cancel callbacks synchronously before releasing ownership or continuing shutdown.
// ReSharper disable MethodHasAsyncOverload
// Deserialized payloads can contain null despite non-nullable model annotations.
// ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract

using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Security.Principal;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Client for the fixed local network-monitor service endpoint.</summary>
public sealed class NetworkServiceClient : INetworkTrafficConnection
{
    private readonly NamedPipeClientStream _pipe;
    private readonly TimeProvider _snapshotClock;
    private readonly SemaphoreSlim _requests = new(1, 1);
    private long _lastRequest;
    private bool _subscribed;
    private bool _allProcesses;
    private int _disposed;

    internal NetworkServiceClient(NamedPipeClientStream pipe, TimeProvider? snapshotClock = null)
    {
        _pipe = pipe;
        _snapshotClock = snapshotClock ?? TimeProvider.System;
    }

    public static async Task<NetworkServiceClient> ConnectAsync(CancellationToken token)
    {
        NamedPipeClientStream? pipe = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await ProtectedServiceIdentity.EnsureRunningAsync(ProtectedServiceEndpoints.Network, timeout.Token)
                .ConfigureAwait(false);
            pipe = await ConnectProtectedPipeAsync(NetworkServiceProtocol.PipeName, timeout.Token)
                .ConfigureAwait(false);
            ProtectedServiceIdentity.Verify(ProtectedServiceEndpoints.Network, pipe.SafePipeHandle);
            // The service authenticates the connected Windows token and enforces its provisioned SID list.
            return new NetworkServiceClient(pipe);
        }
        catch
        {
            pipe?.Dispose();
            throw;
        }
    }

    public Task SubscribeAsync(CancellationToken token)
    {
        return SubscribeAsync(false, token);
    }

    /// <summary>Requests a scoped subscription or administrator-authorized traffic for all processes.</summary>
    public async Task SubscribeAsync(bool allProcesses, CancellationToken token)
    {
        await _requests.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_subscribed) return;
            if (allProcesses && !(await SendCoreAsync("status", token).ConfigureAwait(false)).SupportsAllProcesses)
                throw new NetworkServiceScopeUnsupportedException();
            await SendCoreAsync(allProcesses ? "subscribe-all" : "subscribe", token).ConfigureAwait(false);
            _allProcesses = allProcesses;
            _subscribed = true;
        }
        finally
        {
            _requests.Release();
        }
    }

    public async Task<ProcessNetworkSnapshot> SnapshotAsync(CancellationToken token)
    {
        await _requests.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (!_subscribed) throw new InvalidOperationException("Subscribe before requesting network readings.");
            if (_lastRequest != 0)
                // Timer delays can finish before the monotonic one-second server limit.
                while (true)
                {
                    var wait = TimeSpan.FromSeconds(1) - _snapshotClock.GetElapsedTime(_lastRequest);
                    if (wait <= TimeSpan.Zero) break;
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds)), _snapshotClock,
                            token)
                        .ConfigureAwait(false);
                }

            var response = await SendCoreAsync("snapshot", token).ConfigureAwait(false);
            _lastRequest = _snapshotClock.GetTimestamp();
            var snapshot = response.Snapshot ?? throw new InvalidDataException("Network service returned no snapshot.");
            if (snapshot.AllProcesses != _allProcesses)
                throw new InvalidDataException("The network service returned a different traffic scope.");
            ValidateSnapshot(snapshot);
            return snapshot;
        }
        catch (InvalidDataException)
        {
            _subscribed = false;
            _pipe.Dispose();
            throw;
        }
        finally
        {
            _requests.Release();
        }
    }

    internal static void ValidateSnapshot(ProcessNetworkSnapshot snapshot)
    {
        if (HasInvalidHeader(snapshot) || HasInvalidWindow(snapshot) || HasInvalidReadings(snapshot))
            throw new InvalidDataException("Network service snapshot is invalid.");
    }

    private static bool HasInvalidHeader(ProcessNetworkSnapshot snapshot)
    {
        const ProcessNetworkIncompleteReason knownReasons = ProcessNetworkIncompleteReason.OwnershipUnavailable |
                                                            ProcessNetworkIncompleteReason.InvalidEvent |
                                                            ProcessNetworkIncompleteReason.QueueOverflow |
                                                            ProcessNetworkIncompleteReason.NativeLoss |
                                                            ProcessNetworkIncompleteReason.AmbiguousLifetime |
                                                            ProcessNetworkIncompleteReason.CapacityExceeded |
                                                            ProcessNetworkIncompleteReason.EventTimestamp |
                                                            ProcessNetworkIncompleteReason.ClockDiscontinuity;
        const ProcessNetworkQuality knownFlowQuality =
            ProcessNetworkQuality.WarmingUp | ProcessNetworkQuality.Provisional |
            ProcessNetworkQuality.Incomplete | ProcessNetworkQuality.CapacityExceeded |
            ProcessNetworkQuality.Unavailable | ProcessNetworkQuality.Discontinuity;
        return snapshot.SubscriptionId == Guid.Empty || snapshot.Frequency <= 0 || snapshot.TimestampQpc < 0 ||
               snapshot.WindowStartQpc < 0 ||
               (snapshot.IncompleteReasons & ~knownReasons) != 0 ||
               (snapshot.IncompleteReasons != ProcessNetworkIncompleteReason.None &&
                !snapshot.Quality.HasFlag(ProcessNetworkQuality.Incomplete)) ||
               !Enum.IsDefined(snapshot.Failure) || (snapshot.FlowQuality & ~knownFlowQuality) != 0 ||
               (snapshot.Failure != ProcessNetworkFailure.None &&
                !snapshot.Quality.HasFlag(ProcessNetworkQuality.Unavailable));
    }

    private static bool HasInvalidWindow(ProcessNetworkSnapshot snapshot)
    {
        return snapshot.WindowStartQpc > snapshot.WindowEndQpc || snapshot.WindowEndQpc > snapshot.TimestampQpc ||
               snapshot.Sequence < 0 || snapshot.EventsLost < 0 || snapshot.LateEvents < 0 ||
               snapshot.DroppedEvents < 0 ||
               (!snapshot.Quality.HasFlag(ProcessNetworkQuality.Unavailable) &&
                (snapshot.Generation == Guid.Empty || snapshot.Sequence == 0));
    }

    private static bool HasInvalidReadings(ProcessNetworkSnapshot snapshot)
    {
        return snapshot.Processes is null || snapshot.Flows is null || snapshot.Processes.Count > 8192 ||
               snapshot.Flows.Count > 65536 || (!snapshot.FlowTrafficSupported && snapshot.Flows.Count != 0) ||
               snapshot.Processes.Any(reading =>
                   reading is null || reading.ProcessId <= 0 || reading.CreationTicks <= 0 ||
                   reading.ReceivedBytes < 0 || reading.SentBytes < 0 ||
                   reading.OwnerSid is { Length: 0 or > 184 } || reading.ImagePath is { Length: 0 or > 32767 } ||
                   (reading.ReceiveBytesPerSecond is { } receive &&
                    (!double.IsFinite(receive) || receive < 0)) ||
                   (reading.SendBytesPerSecond is { } send &&
                    (!double.IsFinite(send) || send < 0))) ||
               snapshot.Flows.Any(flow => flow is null || flow.ProcessId <= 0 || flow.CreationTicks <= 0 ||
                                          !Enum.IsDefined(flow.Protocol) || !ValidFlowEndpoints(flow) ||
                                          flow.ReceivedBytes < 0 || flow.SentBytes < 0 || flow.CounterEpoch < 0 ||
                                          (flow.ReceiveBytesPerSecond is { } receive &&
                                           (!double.IsFinite(receive) || receive < 0)) ||
                                          (flow.SendBytesPerSecond is { } send &&
                                           (!double.IsFinite(send) || send < 0))) ||
               snapshot.Flows.Where(flow => flow is not null)
                   .Select(flow => (flow.ProcessId, flow.CreationTicks, flow.Protocol, flow.LocalEndpoint,
                       flow.RemoteEndpoint))
                   .Distinct().Count() != snapshot.Flows.Count;
    }

    private static bool ValidFlowEndpoints(ProcessNetworkFlowReading flow)
    {
        return IPEndPoint.TryParse(flow.LocalEndpoint, out var local) &&
               IPEndPoint.TryParse(flow.RemoteEndpoint, out var remote) &&
               local.AddressFamily == remote.AddressFamily;
    }

    private async Task<NetworkServiceResponse> SendCoreAsync(string operation, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await NetworkServiceProtocol.WriteAsync(_pipe,
                    new NetworkServiceRequest(NetworkServiceProtocol.Version, operation)
                        { SupportsFlowCounterEpochs = operation == "snapshot" }, timeout.Token)
                .ConfigureAwait(false);
            var response = await NetworkServiceProtocol.ReadAsync<NetworkServiceResponse>(_pipe, timeout.Token)
                .ConfigureAwait(false);
            ValidateResponse(response);
            return response;
        }
        catch (Exception exception)
        {
            _subscribed = false;
            _pipe.Dispose(); // A timed out/invalid length-prefixed exchange cannot be safely resumed.
            if (!token.IsCancellationRequested)
                Trace.TraceWarning("Network.RequestFailed operation={0} elapsedMs={1}: {2}",
                    operation switch
                    {
                        "subscribe" or "subscribe-all" => RequestOperation.Subscribe,
                        "snapshot" => RequestOperation.Snapshot,
                        "unsubscribe" => RequestOperation.Unsubscribe, _ => RequestOperation.Unknown
                    },
                    Stopwatch.GetElapsedTime(started).TotalMilliseconds, exception);
            throw;
        }
    }

    internal static void ValidateResponse(NetworkServiceResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Version != NetworkServiceProtocol.Version)
            throw new NetworkServiceProtocolMismatchException(response.Version, NetworkServiceProtocol.Version);
        if (response.Status != "ok") throw new InvalidOperationException("Network service rejected the request.");
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _requests.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                if (_subscribed && _pipe.IsConnected)
                    await SendCoreAsync("unsubscribe", timeout.Token).ConfigureAwait(false);
            }
            finally
            {
                _requests.Release();
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException
                                              or InvalidOperationException or InvalidDataException)
        {
        }
        finally
        {
            _pipe.Dispose();
        }
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(NetworkServiceClient));
    }

    private enum RequestOperation
    {
        Unknown,
        Subscribe,
        Snapshot,
        Unsubscribe
    }

    // Request data rights explicitly; GENERIC_WRITE can include FILE_CREATE_PIPE_INSTANCE.
    internal static async Task<NamedPipeClientStream> ConnectProtectedPipeAsync(string pipeName,
        CancellationToken token)
    {
        var pipe = new NamedPipeClientStream(".", pipeName,
            PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadPermissions |
            PipeAccessRights.Synchronize,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
        try
        {
            await pipe.ConnectAsync(token).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }
}

/// <summary>The authenticated service does not implement the client's protocol version.</summary>
public sealed class NetworkServiceProtocolMismatchException(int actualVersion, int expectedVersion)
    : InvalidOperationException(
        $"Network service protocol {actualVersion} does not match required version {expectedVersion}.")
{
    public int ActualVersion { get; } = actualVersion;
    public int ExpectedVersion { get; } = expectedVersion;
}

/// <summary>The installed service cannot grant all-process traffic subscriptions.</summary>
public sealed class NetworkServiceScopeUnsupportedException()
    : InvalidOperationException("The network service does not support all-process traffic.");