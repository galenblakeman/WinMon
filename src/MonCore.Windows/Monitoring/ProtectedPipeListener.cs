// Close handles and cancel callbacks synchronously before releasing ownership or continuing shutdown.
// ReSharper disable MethodHasAsyncOverload

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;

namespace MonCore.Windows.Monitoring;

/// <summary>
/// Accept loop and request limits for a protected service pipe. At most <see cref="MaximumClients"/> authenticated
/// clients are served at once; a client that connects while every slot is busy is disconnected immediately rather
/// than left waiting. A spare instance owns the pipe name for as long as the loop runs.
/// </summary>
public sealed class ProtectedPipeListener(
    IReadOnlyCollection<string> allowedSids,
    Func<bool, NamedPipeServerStream> createPipe,
    Func<NamedPipeServerStream, string, CancellationToken, Task> serve,
    string name)
{
    public const int MaximumClients = 8;
    private const int MaximumClientsPerSid = 2;
    private const int MaximumNonCollectorClients = MaximumClients - MaximumClientsPerSid;
    private const int MaximumRequestsPerSecond = 16;
    private readonly SemaphoreSlim _clients = new(MaximumClients, MaximumClients);
    private readonly Lock _clientGate = new();
    private readonly Dictionary<string, int> _clientsBySid = new(StringComparer.Ordinal);
    private int _nonCollectorClients;
    private readonly ConcurrentDictionary<Task, byte> _handlers = new();
    private int _firstInstance = 1;

    public async Task RunAsync(CancellationToken token)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token);
        NamedPipeServerStream? pending = null;
        try
        {
            pending = CreatePipe(); // FIRST_PIPE_INSTANCE anchor: never leave the name unowned while running.
            while (!token.IsCancellationRequested)
            {
                var pipe = pending;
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
            try
            {
                await Task.WhenAll(_handlers.Keys.ToArray()).ConfigureAwait(false);
            }
            finally
            {
                pending?.Dispose();
            }
        }
    }

    /// <summary>Rejects a connection that sends more than 16 requests within one second.</summary>
    public static void CountRequest(ref long window, ref int requests)
    {
        var now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(window, now) >= TimeSpan.FromSeconds(1))
        {
            window = now;
            requests = 0;
        }

        if (++requests <= MaximumRequestsPerSecond) return;
        // The diagnostic log keeps exception types but not messages, so record the measurement separately.
        Trace.TraceWarning("PipeControlRateExceeded requests={0}", requests);
        throw new InvalidDataException("Control request rate exceeded.");
    }

    /// <summary>Rejects a snapshot requested less than one second after the connection's previous snapshot.</summary>
    public static void CheckSnapshotInterval(TimeProvider clock, ref long lastSnapshot)
    {
        var now = clock.GetTimestamp();
        if (lastSnapshot != 0 && clock.GetElapsedTime(lastSnapshot, now) is var interval &&
            interval < TimeSpan.FromSeconds(1))
        {
            Trace.TraceWarning("PipeSnapshotRateExceeded intervalMs={0}", interval.TotalMilliseconds);
            throw new InvalidDataException("Snapshot request rate exceeded.");
        }

        lastSnapshot = now;
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken stopping)
    {
        string? admittedSid = null;
        try
        {
            var sid = ProtectedServicePipe.AuthenticateClient(pipe, allowedSids);
            if (!TryAdmit(sid)) throw new UnauthorizedAccessException("Pipe client capacity exceeded.");
            admittedSid = sid;
            await serve(pipe, sid, stopping).ConfigureAwait(false);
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
            Trace.TraceWarning("{0}.PipeConnectionRejected: {1}", name, ex);
        }
        catch (Exception ex)
        {
            Trace.TraceError("{0}.PipeConnectionFailed: {1}", name, ex);
        }
        finally
        {
            if (admittedSid is not null) Release(admittedSid);
            pipe.Dispose();
            _clients.Release();
        }
    }

    private bool TryAdmit(string sid)
    {
        lock (_clientGate)
        {
            _clientsBySid.TryGetValue(sid, out var count);
            if (count >= MaximumClientsPerSid ||
                !IsCollector(sid) && _nonCollectorClients >= MaximumNonCollectorClients) return false;
            _clientsBySid[sid] = count + 1;
            if (!IsCollector(sid)) _nonCollectorClients++;
            return true;
        }
    }

    private void Release(string sid)
    {
        lock (_clientGate)
        {
            var count = _clientsBySid[sid];
            if (count == 1) _clientsBySid.Remove(sid);
            else _clientsBySid[sid] = count - 1;
            if (!IsCollector(sid)) _nonCollectorClients--;
        }
    }

    private static bool IsCollector(string sid) =>
        string.Equals(sid, BackgroundCollection.ServiceSid, StringComparison.Ordinal);

    private NamedPipeServerStream CreatePipe()
    {
        return createPipe(Interlocked.Exchange(ref _firstInstance, 0) == 1);
    }
}
