using System.Diagnostics;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using MonCore.Windows.Diagnostics;
using MonCore.Windows.Monitoring;

namespace WinMon.Monitoring;

/// <summary>Runs a signed, elevated service setup helper over a private authenticated pipe.</summary>
internal sealed class NetworkSetupBroker
{
    private static readonly Version MinimumInstalledVersion = new(7, 0, 0);
    private static readonly TimeSpan SetupDeadline = TimeSpan.FromSeconds(90);

    private static readonly string[] FailurePhases =
    [
        "prepare", "archive", "helper", "policy", "protect", "inventory", "verify", "stop", "swap", "service",
        "registration", "unknown"
    ];

    private static readonly HashSet<string> CollectionOperations = new(StringComparer.Ordinal)
        { "install", "enable", "disable", "clear", "remove", "remove-and-clear", "uninstall", "uninstall-and-clear" };

    internal static NetworkSetupBroker Network { get; } = new("network", "Network",
    [
        ("WinMon.NetworkSetup.exe", "WinMon.NetworkSetup.exe"),
        ("WinMon.NetworkSetup.Service.zip", "network-service.zip"),
        ("WinMon.NetworkSetup.Manifest.json", "network-service-manifest.json"),
        ("WinMon.NetworkSetup.Manifest.sig", "network-service-manifest.sig")
    ], FailurePhases);

    internal static NetworkSetupBroker Collection { get; } = new("collection", "Network",
    [
        ("WinMon.CollectionSetup.exe", "WinMon.CollectionSetup.exe"),
        ("WinMon.CollectionSetup.Service.zip", "collection-service.zip"),
        ("WinMon.CollectionSetup.Manifest.json", "collection-service-manifest.json"),
        ("WinMon.CollectionSetup.Manifest.sig", "collection-service-manifest.sig")
    ], FailurePhases);

    // The sensor install also runs the PawnIO driver installer, which needs a longer deadline and two extra phases.
    internal static NetworkSetupBroker Sensor { get; } = new("sensor", "Sensor",
    [
        ("WinMon.SensorSetup.exe", "WinMon.SensorSetup.exe"),
        ("WinMon.SensorSetup.Service.zip", "sensor-service.zip"),
        ("WinMon.SensorSetup.Manifest.json", "sensor-service-manifest.json"),
        ("WinMon.SensorSetup.Manifest.sig", "sensor-service-manifest.sig")
    ], [..FailurePhases, "pawnio", "pawnio-pending"], TimeSpan.FromMinutes(4));

    private readonly string _service;
    private readonly string _label;
    private readonly (string Resource, string File)[] _assets;
    private readonly HashSet<string> _failurePhases;
    private readonly TimeSpan? _installDeadline;
    private readonly ProtectedServiceEndpoint _endpoint;
    private readonly ProtectedSetupPackageDescriptor _package;

    private NetworkSetupBroker(string service, string label, (string Resource, string File)[] assets,
        string[] failurePhases, TimeSpan? installDeadline = null)
    {
        _service = service;
        _label = label;
        _assets = assets;
        _failurePhases = new HashSet<string>(failurePhases, StringComparer.Ordinal);
        _installDeadline = installDeadline;
        (_endpoint, _package) = ServiceSetupBatchWire.Describe(service);
    }

    internal bool HasAssets => Supported && _assets.All(asset =>
        typeof(NetworkSetupBroker).Assembly.GetManifestResourceInfo(asset.Resource) is not null);

    /// <summary>The installed service predates this app, so setup would replace it with the bundled version.</summary>
    internal bool Outdated => HasAssets &&
                              _endpoint.IsInstalledOlderThan(typeof(NetworkSetupBroker).Assembly.GetName().Version!);

    internal bool BelowUpdateMinimum => HasAssets && _endpoint.IsInstalledOlderThan(MinimumInstalledVersion);

    internal static bool IsAvailable => Network.HasAssets;

    internal static bool CollectionAvailable => Supported &&
        !File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag")) && Collection.HasAssets;

    internal static bool ServiceOutdated => Network.Outdated;

    internal static bool ServiceBelowUpdateMinimum => Network.BelowUpdateMinimum;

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
        ArgumentNullException.ThrowIfNull(verify);
        Trace.TraceInformation(_label + ".SetupStart operation=" + operation);
        await RunSetupSessionAsync(operation, verify, token).ConfigureAwait(false);
    }

    internal async Task RunSetupSessionAsync(string operation, Func<CancellationToken, Task> verify,
        CancellationToken token)
    {
        var install = operation == "install";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(install && _installDeadline is { } deadline ? deadline : SetupDeadline);
        var root = Path.Combine(Path.GetTempPath(), _endpoint.SetupPipePrefix + Guid.NewGuid().ToString("N"));
        var pipeName = _endpoint.SetupPipePrefix + Guid.NewGuid().ToString("N");
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var pipe = NetworkSetupPipe.Create(pipeName);
        SetupHelperProcess? process = null;
        var waitForHelper = false;
        var driverPending = false;
        try
        {
            using var package = await OpenPackageAsync(root, timeout.Token).ConfigureAwait(false);
            process = await ServiceSetupBatch.StartAsync(
                CreateStartInfo(package.HelperStream.Name, root, pipeName, nonce), _service, pipeName, nonce,
                _label + " setup did not start.", timeout.Token).ConfigureAwait(false);
            // Hold the process handle across the exchange so a reused PID cannot authenticate a replacement.
            await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            if (NetworkSetupPipe.ClientProcessId(pipe) != process.Id || process.HasExited)
                throw new UnauthorizedAccessException($"Unexpected {_service} setup process.");
            // Give the helper its setup deadline plus time to report a still-running driver installer.
            if (install && _installDeadline is { } connected) timeout.CancelAfter(connected);
            await ExchangeAsync(pipe, nonce, operation, verify, timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException(_label + " setup failed.");
            Trace.TraceInformation(_label + ".SetupComplete operation=" + operation);
            if (install) ValidateLoggingDirectories();
        }
        catch (Exception error)
        {
            driverPending = DriverInstallerPending(error);
            waitForHelper = !driverPending;
            // Close the pipe before waiting for the helper so it can detect failure and roll back.
            // ReSharper disable once DisposeOnUsingVariable
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            await CleanupAsync(process, root, waitForHelper, driverPending).ConfigureAwait(false);
        }
    }

    internal static bool DriverInstallerPending(Exception error)
    {
        return error is NetworkSetupFailedException { Phase: "pawnio-pending" };
    }

    private void ValidateRequest(string operation)
    {
        if (this == Collection)
        {
            ValidateCollectionRequest(operation, CollectionAvailable);
            return;
        }

        if (!HasAssets) throw new InvalidOperationException($"Signed {_service} setup is unavailable.");
        ValidateOperation(operation);
    }

    internal static void ValidateOperation(string operation)
    {
        // Developer contract errors are not display labels; the UI translates operation failures separately.
        // ReSharper disable once LocalizableElement
        if (operation is not ("install" or "remove"))
            throw new ArgumentException("Invalid setup operation.", nameof(operation));
    }

    internal static void ValidateCollectionRequest(string operation, bool bundleAvailable)
    {
        if (!bundleAvailable) throw new InvalidOperationException("Signed collection setup is unavailable.");
        if (!CollectionOperations.Contains(operation))
            throw new ArgumentException("Invalid collection setup operation.", nameof(operation));
    }

    private async Task<NetworkSetupPackage> OpenPackageAsync(string root, CancellationToken token)
    {
        await Task.Run(() => Extract(root, token), token).ConfigureAwait(false);
        var version = typeof(NetworkSetupBroker).Assembly.GetName().Version!.ToString(3);
        return await Task.Run(() => NetworkSetupPackage.Open(root, version, _package), token).ConfigureAwait(false);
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

    internal async Task ExchangeAsync(Stream pipe, string nonce, string operation,
        Func<CancellationToken, Task> verify, CancellationToken token)
    {
        await NetworkSetupWire.WriteAsync(pipe, new NetworkSetupRequest(NetworkSetupWire.Version, nonce, operation),
            NetworkSetupWireJsonContext.Default.NetworkSetupRequest, token).ConfigureAwait(false);
        await ExpectAsync(pipe, "ready", token).ConfigureAwait(false);
        // Dropping this pipe on cancellation or failed health verification makes setup roll back.
        await verify(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        await NetworkSetupWire.WriteAsync(pipe, new NetworkSetupCommit(NetworkSetupWire.Version, true),
            NetworkSetupWireJsonContext.Default.NetworkSetupCommit, token).ConfigureAwait(false);
        await ExpectAsync(pipe, "complete", token).ConfigureAwait(false);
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

    internal static async Task CleanupAsync(SetupHelperProcess? process, string root, bool waitForHelper,
        bool driverPending)
    {
        if (driverPending && process is not null)
        {
            // The driver installer outlives this session; remove the staging directory once the helper exits.
            _ = CleanupAfterExitAsync(process, root);
            return;
        }

        if (waitForHelper && process is { HasExited: false })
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

        process?.Dispose();
        Cleanup(root);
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
                Trace.TraceWarning("WinMon could not wait for setup cleanup: {0}", error);
            }
        }

        Cleanup(root);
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

    internal async Task ExpectAsync(Stream pipe, string phase, CancellationToken token)
    {
        var reply = await NetworkSetupWire.ReadAsync(pipe, NetworkSetupWireJsonContext.Default.NetworkSetupReply, token)
            .ConfigureAwait(false);
        if (reply.Version != NetworkSetupWire.Version)
            throw new InvalidDataException($"Unexpected {_service} setup response.");
        if (reply.Phase == "failed" && reply.FailurePhase is not null && _failurePhases.Contains(reply.FailurePhase) &&
            reply.ErrorCode != 0)
        {
            // Only these protocol-defined phases may enter the log template.
            Trace.TraceError(_label + ".SetupFailed phase=" + reply.FailurePhase + " code={0}", reply.ErrorCode);
            throw new NetworkSetupFailedException(reply.FailurePhase, reply.ErrorCode, reply.FailureMessage, _label);
        }

        if (reply.Phase != phase || reply.FailurePhase is not null || reply.ErrorCode != 0 || reply.FailureMessage is not null)
            throw new InvalidDataException($"Unexpected {_service} setup response.");
    }

    internal void Extract(string root, CancellationToken token)
    {
        SetupPackageExtraction.Extract(typeof(NetworkSetupBroker).Assembly, _assets, root,
            $"Missing signed {_service} setup asset.", token);
    }
}

internal sealed class NetworkSetupFailedException(string phase, int errorCode, string? detail = null,
    string service = "Network")
    : InvalidOperationException($"{service} setup failed during {phase} ({errorCode}).")
{
    internal string Phase { get; } = phase;
    internal int ErrorCode { get; } = errorCode;
    internal string? Detail { get; } = detail;
}
