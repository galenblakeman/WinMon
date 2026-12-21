// Close handles and cancel callbacks synchronously before releasing ownership or continuing shutdown.
// ReSharper disable MethodHasAsyncOverload

using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.NetworkService;

/// <summary>Bounded, local-only pipe server. Authentication always uses the connected token, never request data.</summary>
internal sealed class NetworkPipeServer(
    IReadOnlyCollection<string> allowedSids,
    Func<string, bool, CancellationToken, Task<IAsyncDisposable>> subscribe,
    Func<string, bool, ProcessNetworkSnapshot> snapshot,
    string pipeName = NetworkServiceProtocol.PipeName,
    TimeProvider? snapshotClock = null,
    Func<bool, NamedPipeServerStream>? createPipe = null)
{
    private readonly string _serverSid = ProtectedServicePipe.GetCurrentSid();
    private readonly TimeProvider _snapshotClock = snapshotClock ?? TimeProvider.System;

    internal NetworkPipeServer(IReadOnlyCollection<string> allowedSids,
        Func<string, CancellationToken, Task<IAsyncDisposable>> subscribe,
        Func<string, ProcessNetworkSnapshot> snapshot, string pipeName, TimeProvider? snapshotClock = null)
        : this(allowedSids, (sid, _, token) => subscribe(sid, token), (sid, _) => snapshot(sid), pipeName,
            snapshotClock)
    {
    }

    internal Task RunAsync(CancellationToken token)
    {
        return new ProtectedPipeListener(allowedSids, CreatePipe, ServeAsync, "Network").RunAsync(token);
    }

    private NamedPipeServerStream CreatePipe(bool firstInstance)
    {
        return createPipe?.Invoke(firstInstance) ??
               ProtectedServicePipe.CreateServer(pipeName, allowedSids, _serverSid,
                   ProtectedPipeListener.MaximumClients, NetworkServiceProtocol.MaximumMessageBytes, firstInstance);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, string sid, CancellationToken stopping)
    {
        IAsyncDisposable? lease = null;
        var allProcesses = false;
        var lastSnapshot = 0L;
        var subscriptionId = Guid.NewGuid();
        var generation = Guid.Empty;
        var sequence = 0L;
        var requestWindow = Stopwatch.GetTimestamp();
        var requests = 0;
        var operation = PipeOperation.None;
        var stage = PipeStage.Read;
        var started = Stopwatch.GetTimestamp();
        try
        {
            while (!stopping.IsCancellationRequested && pipe.IsConnected)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                stage = PipeStage.Read;
                started = Stopwatch.GetTimestamp();
                var request = await NetworkServiceProtocol.ReadAsync<NetworkServiceRequest>(pipe, timeout.Token,
                    NetworkServiceProtocol.MaximumRequestBytes).ConfigureAwait(false);
                operation = ClassifyOperation(request.Operation);
                ProtectedPipeListener.CountRequest(ref requestWindow, ref requests);
                stage = PipeStage.Write;
                if (request.Version != NetworkServiceProtocol.Version)
                {
                    await NetworkServiceProtocol.WriteAsync(pipe,
                            new NetworkServiceResponse(NetworkServiceProtocol.Version, "version-mismatch"),
                            timeout.Token)
                        .ConfigureAwait(false);
                    return;
                }

                switch (request.Operation)
                {
                    case "status":
                        await NetworkServiceProtocol.WriteAsync(pipe,
                                new NetworkServiceResponse(NetworkServiceProtocol.Version, "ok")
                                    { SupportsAllProcesses = true },
                                timeout.Token)
                            .ConfigureAwait(false);
                        break;
                    case "subscribe" or "subscribe-all" when lease is null:
                        stage = PipeStage.Subscribe;
                        allProcesses = request.Operation == "subscribe-all";
                        if (allProcesses) RequireAdministrator(pipe, sid);
                        lease = await subscribe(sid, allProcesses, timeout.Token).ConfigureAwait(false);
                        stage = PipeStage.Write;
                        await NetworkServiceProtocol.WriteAsync(pipe,
                                new NetworkServiceResponse(NetworkServiceProtocol.Version, "ok"), timeout.Token)
                            .ConfigureAwait(false);
                        break;
                    case "snapshot" when lease is not null:
                        stage = PipeStage.Snapshot;
                        if (allProcesses) RequireAdministrator(pipe, sid);
                        var current = PrepareSnapshot(sid, allProcesses, request.SupportsFlowCounterEpochs,
                            subscriptionId, ref lastSnapshot, ref generation, ref sequence);
                        stage = PipeStage.Write;
                        await NetworkServiceProtocol.WriteSnapshotAsync(pipe, current, FitSnapshot, timeout.Token)
                            .ConfigureAwait(false);
                        break;
                    case "unsubscribe" when lease is not null:
                        stage = PipeStage.Unsubscribe;
                        await lease.DisposeAsync().ConfigureAwait(false);
                        lease = null;
                        stage = PipeStage.Write;
                        await NetworkServiceProtocol.WriteAsync(pipe,
                                new NetworkServiceResponse(NetworkServiceProtocol.Version, "ok"), timeout.Token)
                            .ConfigureAwait(false);
                        return;
                    default:
                        throw new InvalidDataException("Unsupported network service operation.");
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (EndOfStreamException) when (stage == PipeStage.Read)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Network.PipeRequestFailed operation={0} stage={1} subscribed={2} elapsedMs={3}: {4}",
                operation, stage, lease is not null, Stopwatch.GetElapsedTime(started).TotalMilliseconds, ex);
        }
        finally
        {
            if (lease is not null) await lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static PipeOperation ClassifyOperation(string operation)
    {
        return operation switch
        {
            "status" => PipeOperation.Status,
            "subscribe" or "subscribe-all" => PipeOperation.Subscribe,
            "snapshot" => PipeOperation.Snapshot,
            "unsubscribe" => PipeOperation.Unsubscribe,
            _ => PipeOperation.Unknown
        };
    }

    private static void RequireAdministrator(NamedPipeServerStream pipe, string sid)
    {
        // The authenticated collector SID belongs only to the administrator-registered collection service.
        if (IsCollector(sid)) return;
        pipe.RunAsClient(() =>
        {
            using var identity = WindowsIdentity.GetCurrent(true);
            if (identity is null || !string.Equals(identity.User?.Value, sid, StringComparison.Ordinal) ||
                !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException("All-process traffic requires an elevated administrator.");
        });
    }

    internal static bool IsCollector(string sid) =>
        string.Equals(sid, BackgroundCollection.ServiceSid, StringComparison.Ordinal);

    private ProcessNetworkSnapshot PrepareSnapshot(string sid, bool allProcesses, bool supportsFlowCounterEpochs,
        Guid subscriptionId, ref long lastSnapshot, ref Guid generation, ref long sequence)
    {
        ProtectedPipeListener.CheckSnapshotInterval(_snapshotClock, ref lastSnapshot);
        var current = snapshot(sid, allProcesses);
        if (!supportsFlowCounterEpochs && current.Flows.Any(flow => flow.CounterEpoch != 0))
            current = current with
            {
                Flows = current.Flows.Where(flow => flow.CounterEpoch == 0).ToArray(),
                FlowQuality = current.FlowQuality | ProcessNetworkQuality.Incomplete
            };
        if (generation != current.Generation)
        {
            generation = current.Generation;
            sequence = 0;
        }

        return current with
        {
            SubscriptionId = subscriptionId, Sequence = checked(++sequence), AllProcesses = allProcesses
        };
    }

    internal static ProcessNetworkSnapshot FitSnapshot(ProcessNetworkSnapshot snapshot)
    {
        if (snapshot.Flows.Count == 0) return snapshot;
        var empty = snapshot with { Flows = [] };
        // Empty-array brackets remain; only element bytes and separators consume the remaining budget.
        var remaining = NetworkServiceProtocol.MaximumMessageBytes -
                        JsonSerializer.SerializeToUtf8Bytes(new NetworkServiceResponse(NetworkServiceProtocol.Version,
                            "ok", empty)).Length;
        var count = 0;
        foreach (var flow in snapshot.Flows)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(flow).Length + (count == 0 ? 0 : 1);
            if (bytes > remaining) break;
            remaining -= bytes;
            count++;
        }

        if (count == snapshot.Flows.Count) return snapshot;

        var trimmed = snapshot with
        {
            Flows = snapshot.Flows.Take(count).ToArray(),
            FlowQuality = snapshot.FlowQuality | ProcessNetworkQuality.Incomplete |
                          ProcessNetworkQuality.CapacityExceeded
        };
        while (trimmed.Flows.Count > 0 && !Fits(trimmed))
            trimmed = trimmed with { Flows = trimmed.Flows.Take(trimmed.Flows.Count - 1).ToArray() };
        return trimmed;

        static bool Fits(ProcessNetworkSnapshot value)
        {
            return JsonSerializer.SerializeToUtf8Bytes(new NetworkServiceResponse(NetworkServiceProtocol.Version,
                "ok", value)).Length <= NetworkServiceProtocol.MaximumMessageBytes;
        }
    }

    private enum PipeOperation
    {
        None,
        Status,
        Subscribe,
        Snapshot,
        Unsubscribe,
        Unknown
    }

    private enum PipeStage
    {
        Read,
        Subscribe,
        Snapshot,
        Write,
        Unsubscribe
    }
}