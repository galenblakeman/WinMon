// Close handles and cancel callbacks synchronously before releasing ownership or continuing shutdown.
// ReSharper disable MethodHasAsyncOverload

using System.Collections.Concurrent;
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
    private const int MaximumClients = 8;
    private readonly SemaphoreSlim _clients = new(MaximumClients, MaximumClients);
    private readonly ConcurrentDictionary<Task, byte> _handlers = new();
    private int _firstInstance = 1;
    private readonly string _serverSid = ProtectedServicePipe.GetCurrentSid();
    private readonly TimeProvider _snapshotClock = snapshotClock ?? TimeProvider.System;

    internal NetworkPipeServer(IReadOnlyCollection<string> allowedSids,
        Func<string, CancellationToken, Task<IAsyncDisposable>> subscribe,
        Func<string, ProcessNetworkSnapshot> snapshot, string pipeName, TimeProvider? snapshotClock = null)
        : this(allowedSids, (sid, _, token) => subscribe(sid, token), (sid, _) => snapshot(sid), pipeName,
            snapshotClock)
    {
    }

    internal async Task RunAsync(CancellationToken token)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token);
        NamedPipeServerStream? pending = null;
        try
        {
            pending = CreatePipe(); // FIRST_PIPE_INSTANCE anchor: never leave the name unowned while running.
            while (!token.IsCancellationRequested)
            {
                var pipe = pending ?? throw new InvalidOperationException("Network service listener was lost.");
                try
                {
                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                }
                catch (IOException) when (!token.IsCancellationRequested)
                {
                    // A client that attached and closed before the wait spoils only this instance.
                    pending = CreatePipe(); // Replace it first so the pipe name stays owned.
                    pipe.Dispose();
                    continue;
                }

                token.ThrowIfCancellationRequested();
                if (!_clients.Wait(0))
                {
                    // Keep the spare instance as the name anchor and close this excess connection.
                    pipe.Disconnect();
                    continue;
                }

                try
                {
                    pending = CreatePipe(); // Create the replacement before giving up the connected instance.
                }
                catch
                {
                    _clients.Release();
                    throw;
                }

                var handler = HandleAsync(pipe, stopping.Token);
                _handlers.TryAdd(handler, 0);
                _ = handler.ContinueWith(completed => _handlers.TryRemove(completed, out _),
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            stopping.Cancel();
            var handlers = _handlers.Keys.ToArray();
            try
            {
                await Task.WhenAll(handlers).ConfigureAwait(false);
            }
            finally
            {
                pending?.Dispose();
            }
        }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken stopping)
    {
        try
        {
            var sid = ProtectedServicePipe.AuthenticateClient(pipe, allowedSids);
            await ServeAsync(pipe, sid, stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (EndOfStreamException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException
                                       or InvalidDataException)
        {
            Trace.TraceWarning("Network.PipeConnectionRejected: {0}", ex);
        }
        catch (Exception ex)
        {
            Trace.TraceError("Network pipe request failed: {0}", ex);
        }
        finally
        {
            pipe.Dispose();
            _clients.Release();
        }
    }

    private NamedPipeServerStream CreatePipe()
    {
        var firstInstance = Interlocked.Exchange(ref _firstInstance, 0) == 1;
        return createPipe?.Invoke(firstInstance) ??
               ProtectedServicePipe.CreateServer(pipeName, allowedSids, _serverSid, MaximumClients,
                   NetworkServiceProtocol.MaximumMessageBytes, firstInstance);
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
                var receivedAt = Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(requestWindow, receivedAt).TotalSeconds >= 1)
                {
                    requestWindow = receivedAt;
                    requests = 0;
                }

                if (++requests > 16)
                {
                    Trace.TraceWarning("Network.PipeControlRateExceeded requests={0}", requests);
                    throw new InvalidDataException("Control request rate exceeded.");
                }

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
        var now = _snapshotClock.GetTimestamp();
        if (lastSnapshot != 0 && _snapshotClock.GetElapsedTime(lastSnapshot, now) < TimeSpan.FromSeconds(1))
        {
            Trace.TraceWarning("Network.PipeSnapshotRateExceeded intervalMs={0}",
                _snapshotClock.GetElapsedTime(lastSnapshot, now).TotalMilliseconds);
            throw new InvalidDataException("Snapshot request rate exceeded.");
        }

        lastSnapshot = now;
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