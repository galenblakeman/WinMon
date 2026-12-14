using System.Diagnostics;
using System.IO.Pipes;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using MonCore.Windows.Diagnostics;
using MonCore.Windows.Monitoring;

namespace WinMon.Monitoring;

/// <summary>Runs the signed, elevated CPU-sensor setup helper over a private authenticated pipe.</summary>
internal sealed class SensorSetupBroker
{
    private static readonly Version MinimumInstalledVersion = new(5, 8, 2);

    private static readonly HashSet<string> FailurePhases = new(StringComparer.Ordinal)
    {
        "prepare", "archive", "helper", "policy", "protect", "inventory", "verify", "stop", "swap", "service",
        "registration", "pawnio", "pawnio-pending", "unknown"
    };

    private static readonly (string Resource, string File)[] Assets =
    [
        ("WinMon.SensorSetup.exe", "WinMon.SensorSetup.exe"),
        ("WinMon.SensorSetup.Service.zip", "sensor-service.zip"),
        ("WinMon.SensorSetup.Manifest.json", "sensor-service-manifest.json"),
        ("WinMon.SensorSetup.Manifest.sig", "sensor-service-manifest.sig")
    ];

    internal static bool IsAvailable => Supported && Assets.All(asset =>
        typeof(SensorSetupBroker).Assembly.GetManifestResourceInfo(asset.Resource) is not null);

    /// <summary>The installed service predates this app, so setup would replace it with the bundled version.</summary>
    internal static bool ServiceOutdated => IsAvailable &&
                                            ProtectedServiceEndpoints.Sensor.IsInstalledOlderThan(
                                                typeof(SensorSetupBroker).Assembly.GetName().Version!);

    internal static bool ServiceBelowUpdateMinimum => IsAvailable &&
                                                      ProtectedServiceEndpoints.Sensor.IsInstalledOlderThan(
                                                          MinimumInstalledVersion);

    internal static bool Supported
    {
        get
        {
#if WINMON_STORE
            return false;
#else
            return true;
#endif
        }
    }

    internal async Task RunAsync(string operation, Func<CancellationToken, Task> verify, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(verify);
        ValidateRequest(operation);
        await RunSetupSessionAsync(operation, verify, token).ConfigureAwait(false);
    }

    private static void ValidateRequest(string operation)
    {
        if (!IsAvailable) throw new InvalidOperationException("Signed sensor setup is unavailable.");
        ValidateOperation(operation);
    }

    private static void ValidateOperation(string operation)
    {
        if (operation is not ("install" or "remove"))
            throw new ArgumentException("Invalid setup operation.", nameof(operation));
    }

    private static async Task RunSetupSessionAsync(string operation, Func<CancellationToken, Task> verify,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(operation == "install" ? TimeSpan.FromMinutes(4) : TimeSpan.FromSeconds(90));
        var root = Path.Combine(Path.GetTempPath(), "WinMon.SensorSetup." + Guid.NewGuid().ToString("N"));
        var pipeName = ProtectedServiceEndpoints.Sensor.SetupPipePrefix + Guid.NewGuid().ToString("N");
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var pipe = NetworkSetupPipe.Create(pipeName);
        SetupHelperProcess? process = null;
        var waitForHelper = false;
        var pawnIoPending = false;
        try
        {
            using var package = await OpenPackageAsync(root, timeout.Token).ConfigureAwait(false);
            var startInfo = new ProcessStartInfo(package.HelperStream.Name)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = $"--pipe {pipeName} --token {nonce}", WorkingDirectory = root
            };
            process = await ServiceSetupBatch.StartAsync(startInfo, "sensor", pipeName, nonce,
                "Sensor setup did not start.", timeout.Token)
                .ConfigureAwait(false);
            await ConnectAsync(pipe, process, timeout.Token).ConfigureAwait(false);
            ExtendInstallDeadline(operation, timeout);
            await ExchangeAsync(pipe, nonce, operation, verify, timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            CompleteSetup(operation, process.ExitCode);
        }
        catch (Exception error)
        {
            pawnIoPending = DriverInstallerPending(error);
            waitForHelper = !pawnIoPending;
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            await FinishCleanupAsync(process, root, waitForHelper, pawnIoPending).ConfigureAwait(false);
        }
    }

    internal static bool DriverInstallerPending(Exception error)
    {
        return error is SensorSetupFailedException { Phase: "pawnio-pending" };
    }

    private static async Task<NetworkSetupPackage> OpenPackageAsync(string root, CancellationToken token)
    {
        await Task.Run(() => Extract(root, token), token).ConfigureAwait(false);
        var version = typeof(SensorSetupBroker).Assembly.GetName().Version!.ToString(3);
        return await Task.Run(() => NetworkSetupPackage.Open(root, version, ProtectedServiceEndpoints.SensorPackage),
            token).ConfigureAwait(false);
    }

    private static async Task ConnectAsync(NamedPipeServerStream pipe, SetupHelperProcess process, CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
        if (NetworkSetupPipe.ClientProcessId(pipe) != process.Id || process.HasExited)
            throw new UnauthorizedAccessException("Unexpected sensor setup process.");
    }

    private static void ExtendInstallDeadline(string operation, CancellationTokenSource timeout)
    {
        // Give the helper its setup deadline plus time to report a still-running driver installer.
        if (operation == "install") timeout.CancelAfter(TimeSpan.FromMinutes(4));
    }

    internal static async Task ExchangeAsync(Stream pipe, string nonce, string operation,
        Func<CancellationToken, Task> verify,
        CancellationToken token)
    {
        await NetworkSetupWire.WriteAsync(pipe, new NetworkSetupRequest(NetworkSetupWire.Version, nonce, operation),
            NetworkSetupWireJsonContext.Default.NetworkSetupRequest, token).ConfigureAwait(false);
        await ExpectAsync(pipe, "ready", token).ConfigureAwait(false);
        await verify(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        await NetworkSetupWire.WriteAsync(pipe, new NetworkSetupCommit(NetworkSetupWire.Version, true),
            NetworkSetupWireJsonContext.Default.NetworkSetupCommit, token).ConfigureAwait(false);
        await ExpectAsync(pipe, "complete", token).ConfigureAwait(false);
    }

    private static void CompleteSetup(string operation, int exitCode)
    {
        if (exitCode != 0) throw new InvalidOperationException("Sensor setup failed.");
        if (operation != "install") return;
        try
        {
            LogDirectories.ValidateAppPath();
            LogDirectories.ValidateServicePath();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning("Sensor.SharedLogProvisionUnavailable: {0}", error);
        }
    }

    private static async Task FinishCleanupAsync(SetupHelperProcess? process, string root, bool waitForHelper, bool pawnIoPending)
    {
        if (waitForHelper) await WaitForHelperAsync(process).ConfigureAwait(false);
        CompleteCleanup(process, root, pawnIoPending);
    }

    private static async Task WaitForHelperAsync(SetupHelperProcess? process)
    {
        if (process is not { HasExited: false }) return;
        using var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(exitTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static void CompleteCleanup(SetupHelperProcess? process, string root, bool pawnIoPending)
    {
        if (pawnIoPending && process is not null)
        {
            _ = CleanupAfterExitAsync(process, root);
        }
        else
        {
            process?.Dispose();
            Cleanup(root);
        }
    }

    internal static async Task ExpectAsync(Stream pipe, string phase, CancellationToken token)
    {
        var reply = await NetworkSetupWire.ReadAsync(pipe, NetworkSetupWireJsonContext.Default.NetworkSetupReply, token)
            .ConfigureAwait(false);
        if (reply.Version != NetworkSetupWire.Version)
            throw new InvalidDataException("Unexpected sensor setup response.");
        if (reply.Phase == "failed" && IsFailurePhase(reply.FailurePhase) && reply.ErrorCode != 0)
            throw new SensorSetupFailedException(reply.FailurePhase!, reply.ErrorCode);
        if (reply.Phase != phase || reply.FailurePhase is not null || reply.ErrorCode != 0)
            throw new InvalidDataException("Unexpected sensor setup response.");
    }

    private static bool IsFailurePhase(string? phase)
    {
        return phase is not null && FailurePhases.Contains(phase);
    }

    private static async Task CleanupAfterExitAsync(SetupHelperProcess process, string root)
    {
        using (process)
        {
            try
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Trace.TraceWarning("WinMon could not wait for sensor setup cleanup: {0}", error);
            }
        }

        Cleanup(root);
    }

    private static void Cleanup(string root)
    {
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Extract(string root, CancellationToken token)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User ?? throw new UnauthorizedAccessException("Missing requester identity.");
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var allowed in new[]
                 {
                     sid, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                     new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)
                 })
            security.AddAccessRule(new FileSystemAccessRule(allowed, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
        FileSystemAclExtensions.CreateDirectory(security, root);
        foreach (var asset in Assets)
        {
            token.ThrowIfCancellationRequested();
            using var source = typeof(SensorSetupBroker).Assembly.GetManifestResourceStream(asset.Resource)
                               ?? throw new InvalidDataException("Missing signed sensor setup asset.");
            using var destination = new FileStream(Path.Combine(root, asset.File), FileMode.CreateNew,
                FileAccess.Write, FileShare.None);
            source.CopyTo(destination);
        }
    }
}

internal sealed class SensorSetupFailedException(string phase, int errorCode)
    : InvalidOperationException($"Sensor setup failed during {phase} ({errorCode}).")
{
    internal string Phase { get; } = phase;
    internal int ErrorCode { get; } = errorCode;
}
