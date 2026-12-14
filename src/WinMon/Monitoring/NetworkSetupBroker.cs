using System.Diagnostics;
using System.IO.Pipes;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using MonCore.Windows.Diagnostics;
using MonCore.Windows.Monitoring;

namespace WinMon.Monitoring;

internal sealed class NetworkSetupBroker
{
    private readonly bool _collection;
    internal NetworkSetupBroker(bool collection = false) => _collection = collection;

    private static readonly Version MinimumInstalledVersion = new(5, 8, 2);

    private static readonly (string Resource, string File)[] Assets =
    [
        ("WinMon.NetworkSetup.exe", "WinMon.NetworkSetup.exe"),
        ("WinMon.NetworkSetup.Service.zip", "network-service.zip"),
        ("WinMon.NetworkSetup.Manifest.json", "network-service-manifest.json"),
        ("WinMon.NetworkSetup.Manifest.sig", "network-service-manifest.sig")
    ];

    private static readonly HashSet<string> FailurePhases = new(StringComparer.Ordinal)
    {
        "prepare", "archive", "helper", "policy", "protect", "inventory", "verify", "stop", "swap", "service",
        "registration", "unknown"
    };

    private static readonly (string Resource, string File)[] CollectionAssets =
    [
        ("WinMon.CollectionSetup.exe", "WinMon.CollectionSetup.exe"),
        ("WinMon.CollectionSetup.Service.zip", "collection-service.zip"),
        ("WinMon.CollectionSetup.Manifest.json", "collection-service-manifest.json"),
        ("WinMon.CollectionSetup.Manifest.sig", "collection-service-manifest.sig")
    ];

    private static readonly HashSet<string> Operations = new(StringComparer.Ordinal) { "install", "remove" };
    private static readonly HashSet<string> CollectionOperations = new(StringComparer.Ordinal)
        { "install", "enable", "disable", "clear", "remove", "remove-and-clear", "uninstall", "uninstall-and-clear" };

    internal static bool IsAvailable => Supported && Assets.All(asset =>
        typeof(NetworkSetupBroker).Assembly.GetManifestResourceInfo(asset.Resource) is not null);

    internal static bool CollectionAvailable => Supported &&
        !File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag")) &&
        CollectionAssets.All(asset => typeof(NetworkSetupBroker).Assembly.GetManifestResourceInfo(asset.Resource) is not null);

    /// <summary>The installed service predates this app, so setup would replace it with the bundled version.</summary>
    internal static bool ServiceOutdated => IsAvailable &&
                                            ProtectedServiceEndpoints.Network.IsInstalledOlderThan(
                                                typeof(NetworkSetupBroker).Assembly.GetName().Version!);

    internal static bool ServiceBelowUpdateMinimum => IsAvailable &&
                                                      ProtectedServiceEndpoints.Network.IsInstalledOlderThan(
                                                          MinimumInstalledVersion);

    internal static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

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
        ValidateRequest(operation);
        Trace.TraceInformation("Network.SetupStart operation=" + operation);
        await RunSetupSessionAsync(operation, verify, token).ConfigureAwait(false);
    }

    private async Task RunSetupSessionAsync(string operation, Func<CancellationToken, Task> verify,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var prefix = (_collection ? ProtectedServiceEndpoints.Collection : ProtectedServiceEndpoints.Network).SetupPipePrefix;
        var root = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        var pipeName = prefix + Guid.NewGuid().ToString("N");
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var pipe = NetworkSetupPipe.Create(pipeName);
        SetupHelperProcess? process = null;
        var waitForHelper = false;
        try
        {
            using var package = await OpenPackageAsync(root, timeout.Token).ConfigureAwait(false);
            process = await ServiceSetupBatch.StartAsync(
                CreateStartInfo(package.HelperStream.Name, root, pipeName, nonce),
                _collection ? "collection" : "network", pipeName, nonce,
                "Network setup did not start.", timeout.Token).ConfigureAwait(false);
            await ConnectAndVerifyAsync(pipe, process, nonce, operation, verify, timeout.Token).ConfigureAwait(false);
            await CompleteAsync(pipe, process, timeout.Token).ConfigureAwait(false);
            CompleteSetup(operation);
        }
        catch
        {
            waitForHelper = true;
            // Close the pipe before waiting for the helper so it can detect failure and roll back.
            // ReSharper disable once DisposeOnUsingVariable
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            await CleanupAsync(process, root, waitForHelper).ConfigureAwait(false);
        }
    }

    private static void CompleteSetup(string operation)
    {
        Trace.TraceInformation("Network.SetupComplete operation=" + operation);
        if (operation == "install") ValidateLoggingDirectories();
    }

    private void ValidateRequest(string operation)
    {
        if (_collection)
        {
            ValidateCollectionRequest(operation, CollectionAvailable);
            return;
        }
        EnsureBundleAvailable();
        EnsureValidOperation(operation);
    }

    internal static void ValidateCollectionRequest(string operation, bool bundleAvailable)
    {
        if (!bundleAvailable) throw new InvalidOperationException("Signed collection setup is unavailable.");
        if (!CollectionOperations.Contains(operation))
            throw new ArgumentException("Invalid collection setup operation.", nameof(operation));
    }

    private static void EnsureBundleAvailable()
    {
        if (!IsAvailable) throw new InvalidOperationException("Signed network setup is unavailable.");
    }

    private static void EnsureValidOperation(string operation)
    {
        // Developer contract errors are not display labels; the UI translates operation failures separately.
        // ReSharper disable once LocalizableElement
        if (!Operations.Contains(operation))
            throw new ArgumentException("Invalid setup operation.", nameof(operation));
    }

    private async Task<NetworkSetupPackage> OpenPackageAsync(string root, CancellationToken token)
    {
        await Task.Run(() => Extract(root, token), token).ConfigureAwait(false);
        var version = typeof(NetworkSetupBroker).Assembly.GetName().Version!.ToString(3);
        return await Task.Run(() => NetworkSetupPackage.Open(root, version,
            _collection ? ProtectedServiceEndpoints.CollectionPackage : ProtectedServiceEndpoints.NetworkPackage),
            token).ConfigureAwait(false);
    }

    private static ProcessStartInfo CreateStartInfo(string helperPath, string root, string pipeName, string nonce)
    {
        return new ProcessStartInfo(helperPath)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            Arguments = $"--pipe {pipeName} --token {nonce}",
            WorkingDirectory = root
        };
    }

    private static async Task ConnectAndVerifyAsync(NamedPipeServerStream pipe, SetupHelperProcess process, string nonce,
        string operation,
        Func<CancellationToken, Task> verify, CancellationToken token)
    {
        // Hold the process handle across the exchange so a reused PID cannot authenticate a replacement.
        await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
        if (NetworkSetupPipe.ClientProcessId(pipe) != process.Id || process.HasExited)
            throw new UnauthorizedAccessException("Unexpected network setup process.");
        await NetworkSetupWire.WriteAsync(pipe, new NetworkSetupRequest(NetworkSetupWire.Version, nonce, operation),
            NetworkSetupWireJsonContext.Default.NetworkSetupRequest, token).ConfigureAwait(false);
        await ExpectAsync(pipe, "ready", token).ConfigureAwait(false);
        // Dropping this pipe on cancellation or failed health verification makes setup roll back.
        await verify(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    private static async Task CompleteAsync(Stream pipe, SetupHelperProcess process, CancellationToken token)
    {
        await NetworkSetupWire.WriteAsync(pipe, new NetworkSetupCommit(NetworkSetupWire.Version, true),
            NetworkSetupWireJsonContext.Default.NetworkSetupCommit, token).ConfigureAwait(false);
        await ExpectAsync(pipe, "complete", token).ConfigureAwait(false);
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidOperationException("Network setup failed.");
    }

    private static void ValidateLoggingDirectories()
    {
        try
        {
            LogDirectories.ValidateAppPath();
            LogDirectories.ValidateServicePath();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning("Logging.SharedProvisionUnavailable: {0}", exception);
        }
    }

    private static Task CleanupAsync(SetupHelperProcess? process, string root, bool waitForHelper)
    {
        if (ShouldWaitForHelper(process, waitForHelper)) return CleanupAfterWaitingAsync(process!, root);
        process?.Dispose();
        Cleanup(root);
        return Task.CompletedTask;
    }

    private static bool ShouldWaitForHelper(SetupHelperProcess? process, bool waitForHelper)
    {
        return waitForHelper && process is not null && !process.HasExited;
    }

    private static async Task CleanupAfterWaitingAsync(SetupHelperProcess process, string root)
    {
        await WaitForHelperAsync(process).ConfigureAwait(false);
        process.Dispose();
        Cleanup(root);
    }

    private static async Task WaitForHelperAsync(SetupHelperProcess process)
    {
        using var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(exitTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static void Cleanup(string root)
    {
        // Only this generated directory is removed; never accept a helper-supplied cleanup path.
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static async Task ExpectAsync(Stream pipe, string phase, CancellationToken token)
    {
        var reply = await NetworkSetupWire.ReadAsync(pipe, NetworkSetupWireJsonContext.Default.NetworkSetupReply, token)
            .ConfigureAwait(false);
        if (reply.Version != NetworkSetupWire.Version)
            throw new InvalidDataException("Unexpected network setup response.");
        if (reply.Phase == "failed" && IsFailurePhase(reply.FailurePhase) && reply.ErrorCode != 0)
        {
            // Only these protocol-defined phases may enter the log template.
            Trace.TraceError("Network.SetupFailed phase=" + reply.FailurePhase + " code={0}", reply.ErrorCode);
            throw new NetworkSetupFailedException(reply.FailurePhase!, reply.ErrorCode, reply.FailureMessage);
        }

        if (reply.Phase != phase || reply.FailurePhase is not null || reply.ErrorCode != 0 || reply.FailureMessage is not null)
            throw new InvalidDataException("Unexpected network setup response.");
    }

    private static bool IsFailurePhase(string? phase)
    {
        return phase is not null && FailurePhases.Contains(phase);
    }

    private void Extract(string root, CancellationToken token)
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
        foreach (var asset in _collection ? CollectionAssets : Assets)
        {
            token.ThrowIfCancellationRequested();
            using var source = typeof(NetworkSetupBroker).Assembly.GetManifestResourceStream(asset.Resource)
                               ?? throw new InvalidDataException("Missing signed network setup asset.");
            using var destination = new FileStream(Path.Combine(root, asset.File), FileMode.CreateNew, FileAccess.Write,
                FileShare.None);
            source.CopyTo(destination);
        }
    }
}

internal sealed class NetworkSetupFailedException(string phase, int errorCode, string? detail = null)
    : InvalidOperationException($"Network setup failed during {phase} ({errorCode}).")
{
    internal string Phase { get; } = phase;
    internal int ErrorCode { get; } = errorCode;
    internal string? Detail { get; } = detail;
}
