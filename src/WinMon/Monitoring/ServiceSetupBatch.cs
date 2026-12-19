using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using MonCore.Windows.Monitoring;

namespace WinMon.Monitoring;

// Scope exists while restoring services after an update or removing them at uninstall. Settings operations keep
// their independent approval. The first launch (including a declined UAC) is shared.
internal sealed class ServiceSetupBatch : IAsyncDisposable
{
    private static readonly AsyncLocal<ServiceSetupBatch?> Current = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly string _pipeName = ServiceSetupBatchWire.PipePrefix + Guid.NewGuid().ToString("N");
    private NamedPipeServerStream? _pipe;
    private Process? _host;
    private Task? _connect;
    private Exception? _failure;
    private string? _hostDirectory;
    private readonly Func<ProcessStartInfo, CancellationToken, Task> _connectHost;
    private readonly Func<ServiceSetupLaunchRequest, CancellationToken, Task<SetupHelperProcess>> _launch;

    internal ServiceSetupBatch(Func<ProcessStartInfo, CancellationToken, Task>? connectHost = null,
        Func<ServiceSetupLaunchRequest, CancellationToken, Task<SetupHelperProcess>>? launch = null)
    {
        _connectHost = connectHost ?? ConnectAsync;
        _launch = launch ?? ExchangeAsync;
    }

    internal static async Task RunAsync(Func<Task> restore, ServiceSetupBatch? session = null)
    {
        await using var batch = session ?? new ServiceSetupBatch();
        var previous = Current.Value;
        Current.Value = batch;
        try { await restore(); }
        finally { Current.Value = previous; }
    }

    internal static async Task<SetupHelperProcess> StartAsync(ProcessStartInfo start, string service,
        string pipeName, string nonce, string failureMessage, CancellationToken token)
    {
        if (Current.Value is not { } batch)
            return SetupHelperProcess.Take(await SetupHelperLaunch.StartAsync(start, failureMessage, token)
                .ConfigureAwait(false));
        return await batch.LaunchAsync(start, service, pipeName, nonce, token).ConfigureAwait(false);
    }

    private async Task<SetupHelperProcess> LaunchAsync(ProcessStartInfo start, string service, string pipeName,
        string nonce, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_failure is not null) throw new InvalidOperationException("Service setup batch is unavailable.", _failure);
            _connect ??= _connectHost(start, token);
            await _connect.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return await _launch(new ServiceSetupLaunchRequest(NetworkSetupWire.Version, _nonce, service,
                start.WorkingDirectory, pipeName, nonce), token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _failure = error; // No automatic re-elevation after decline, disconnect or cancellation.
            if (_pipe is not null) await _pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally { _gate.Release(); }
    }

    private async Task ConnectAsync(ProcessStartInfo first, CancellationToken token)
    {
        _hostDirectory = first.WorkingDirectory;
        _pipe = NetworkSetupPipe.Create(_pipeName);
        var start = new ProcessStartInfo(first.FileName)
        {
            UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = first.WorkingDirectory,
            Arguments = $"--batch --pipe {_pipeName} --token {_nonce}"
        };
        _host = await SetupHelperLaunch.StartAsync(start, "Service setup coordinator did not start.", token)
            .ConfigureAwait(false);
        _ = _host.Handle;
        await _pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
        if (_host.HasExited || NetworkSetupPipe.ClientProcessId(_pipe) != _host.Id)
            throw new UnauthorizedAccessException("Unexpected service setup coordinator.");
    }

    private Task<SetupHelperProcess> ExchangeAsync(ServiceSetupLaunchRequest request, CancellationToken token) =>
        ExchangeAsync(_pipe!, request, token);

    internal static async Task<SetupHelperProcess> ExchangeAsync(Stream pipe, ServiceSetupLaunchRequest request,
        CancellationToken token)
    {
        await NetworkSetupWire.WriteAsync(pipe, request,
            ServiceSetupBatchJsonContext.Default.ServiceSetupLaunchRequest, token).ConfigureAwait(false);
        var reply = await NetworkSetupWire.ReadAsync(pipe,
            ServiceSetupBatchJsonContext.Default.ServiceSetupLaunchReply, token).ConfigureAwait(false);
        return InspectSetupProcess(reply);
    }

    private static SetupHelperProcess InspectSetupProcess(ServiceSetupLaunchReply reply)
    {
        if (reply.Version != NetworkSetupWire.Version || reply.ProcessId <= 0 || reply.CreationTime <= 0)
            throw new InvalidDataException("Invalid service setup launch response.");
        return new SetupHelperProcess(reply.ProcessId, reply.CreationTime);
    }

    public async ValueTask DisposeAsync()
    {
        if (_pipe is not null) await _pipe.DisposeAsync().ConfigureAwait(false);
        if (_host is not null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await _host.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                if (_hostDirectory is not null && Directory.Exists(_hostDirectory)) Directory.Delete(_hostDirectory, true);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException)
            {
                Trace.TraceInformation("Service setup coordinator cleanup deferred: {0}", error.Message);
            }
            finally { _host.Dispose(); }
        }
        _gate.Dispose();
    }
}
