using System.IO.Pipes;
using System.Security.Principal;
using MonCore.Windows.Monitoring;

namespace WinMon.NetworkSetup;

internal static class Program
{
    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        try
        {
            var invocation = SetupArguments.Parse(args);
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException("Setup requires an elevated administrator token.");
            return await RunInvocationAsync(invocation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception)
        {
            return 1;
        }
    }

    private static async Task<int> RunInvocationAsync(SetupArguments invocation)
    {
        if (invocation.Batch)
        {
            await ServiceSetupBatchHost.RunAsync(invocation).ConfigureAwait(false);
            return 0;
        }
        if (invocation.Uninstall)
        {
            SetupPaths.RequireInstalledHelper();
            await SetupService.RemoveAsync(CancellationToken.None).ConfigureAwait(false);
            return RestartExitCode();
        }

        if (invocation.RevokeUser is { } sid)
        {
            SetupPaths.RequireInstalledHelper();
            await SetupService.RevokeAsync(sid, CancellationToken.None).ConfigureAwait(false);
            return RestartExitCode();
        }

        await RunHandshakeAsync(invocation).ConfigureAwait(false);
        return 0;
    }

    private static int RestartExitCode()
    {
        return SetupService.RestartRequired ? 3010 : 0;
    }

    internal static async Task RunHandshakeAsync(SetupArguments invocation,
        Func<NetworkSetupPackage>? openPackage = null, SetupHost? host = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        using var package = (openPackage ?? OpenOwnPackage)();
        await using var pipe = new NamedPipeClientStream(".", invocation.PipeName!,
            PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadPermissions |
            PipeAccessRights.Synchronize,
            PipeOptions.Asynchronous | PipeOptions.WriteThrough, TokenImpersonationLevel.Identification,
            HandleInheritability.None);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        using var requester = PipeRequesterIdentity.FromServer(pipe);
        await ExchangeSetupRequestAsync(pipe, invocation, requester.VerifyStillSameProcess, BeginAsync,
            timeout.Token).ConfigureAwait(false);

        Task<SetupTransaction> BeginAsync(string operation)
        {
#if SENSOR_SETUP
            if (operation == "install") timeout.CancelAfter(TimeSpan.FromMinutes(3));
#endif
            return SetupService.BeginAsync(operation, requester.Sid, package, timeout.Token, host
#if SENSOR_SETUP
                , ReportPawnIoPendingAsync
#endif
            );
        }
#if SENSOR_SETUP
        async Task ReportPawnIoPendingAsync()
        {
            using var replyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await NetworkSetupWire.WriteAsync(pipe,
                new NetworkSetupReply(NetworkSetupWire.Version, "failed", "pawnio-pending", 1460),
                NetworkSetupWireJsonContext.Default.NetworkSetupReply, replyTimeout.Token).ConfigureAwait(false);
        }
#endif
    }

    internal static async Task ExchangeSetupRequestAsync(Stream pipe, SetupArguments invocation, Action verifyRequester,
        Func<string, Task<SetupTransaction>> begin, CancellationToken token)
    {
        var request = await NetworkSetupWire.ReadAsync(pipe, NetworkSetupWireJsonContext.Default.NetworkSetupRequest,
            token).ConfigureAwait(false);
        ValidateSetupRequest(invocation, request);
        verifyRequester();
        try
        {
            await using var transaction = await begin(request.Operation).ConfigureAwait(false);
            await CommitOnAcknowledgmentAsync(pipe, verifyRequester, transaction, token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await TryReportSetupFailureAsync(pipe, exception).ConfigureAwait(false);
            throw;
        }
    }

    private static void ValidateSetupRequest(SetupArguments invocation, NetworkSetupRequest request)
    {
        if (request.Version != NetworkSetupWire.Version || !invocation.MatchesToken(request.Token) ||
            !SetupService.SupportsOperation(request.Operation))
            throw new UnauthorizedAccessException("Invalid setup request.");
    }

    private static async Task TryReportSetupFailureAsync(Stream pipe, Exception exception)
    {
        var failure = SetupFailure.From(exception);
        using var replyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await NetworkSetupWire.WriteAsync(pipe,
                new NetworkSetupReply(NetworkSetupWire.Version, "failed", failure.Phase, failure.ErrorCode,
                    failure.InnerException?.Message is { } detail ? detail[..Math.Min(detail.Length, 256)] : null),
                NetworkSetupWireJsonContext.Default.NetworkSetupReply, replyTimeout.Token).ConfigureAwait(false);
        }
        // A failed best-effort reply must not replace the original setup exception.
        // ReSharper disable once EmptyGeneralCatchClause
        catch (Exception)
        {
        }
    }

    private static async Task CommitOnAcknowledgmentAsync(Stream pipe, Action verifyRequester,
        SetupTransaction transaction, CancellationToken token)
    {
        await NetworkSetupWire.WriteAsync(pipe, new NetworkSetupReply(NetworkSetupWire.Version, "ready"),
            NetworkSetupWireJsonContext.Default.NetworkSetupReply, token).ConfigureAwait(false);
        var commit = await NetworkSetupWire
            .ReadAsync(pipe, NetworkSetupWireJsonContext.Default.NetworkSetupCommit, token)
            .ConfigureAwait(false);
        verifyRequester();
        if (commit.Version != NetworkSetupWire.Version || !commit.Commit) throw new OperationCanceledException();
        await transaction.CommitAsync(token).ConfigureAwait(false);
        await NetworkSetupWire.WriteAsync(pipe, new NetworkSetupReply(NetworkSetupWire.Version, "complete"),
            NetworkSetupWireJsonContext.Default.NetworkSetupReply, token).ConfigureAwait(false);
    }

    internal static NetworkSetupPackage OpenOwnPackage()
    {
        var directory = SetupPaths.RequireOwnDirectory();
        var path = Path.GetFullPath(Environment.ProcessPath ??
                                    throw new InvalidOperationException("Missing setup executable."));
        if (!string.Equals(path, Path.Combine(directory, SetupPaths.SetupExecutableName),
                StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Untrusted setup executable name.");
        return NetworkSetupPackage.Open(directory, typeof(Program).Assembly.GetName().Version!.ToString(3),
#if COLLECTION_SETUP
            ProtectedServiceEndpoints.CollectionPackage);
#elif SENSOR_SETUP
            ProtectedServiceEndpoints.SensorPackage);
#else
            ProtectedServiceEndpoints.NetworkPackage);
#endif
    }
}
