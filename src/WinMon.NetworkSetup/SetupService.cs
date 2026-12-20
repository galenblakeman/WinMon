// Close handles and cancel callbacks synchronously before releasing ownership or continuing shutdown.
// ReSharper disable MethodHasAsyncOverload

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using MonCore.Windows.Monitoring;

namespace WinMon.NetworkSetup;

internal static class SetupService
{
    internal static bool RestartRequired { get; private set; }

    internal static bool SupportsOperation(string operation)
    {
#if COLLECTION_SETUP
        return operation is "install" or "enable" or "remove" or "remove-and-clear" or "disable" or "clear" or
            "uninstall" or "uninstall-and-clear";
#else
        return operation is "install" or "remove";
#endif
    }

    internal static async Task<SetupTransaction> BeginAsync(string operation, string requesterSid,
        NetworkSetupPackage package, CancellationToken token, SetupHost? host = null
#if SENSOR_SETUP
        , Func<Task>? reportPawnIoPending = null
#endif
    )
    {
        if (!SupportsOperation(operation)) throw new InvalidDataException("Unsupported setup operation.");
        host ??= new SetupHost();
        host.PrepareParent();
        var lease = await host.AcquireLock(host.InstallDirectory, token).ConfigureAwait(false);
        try
        {
            return await BeginOwnedOperationAsync(operation, requesterSid, package, token, host, lease
#if SENSOR_SETUP
                , reportPawnIoPending
#endif
            ).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lease.Dispose();
            throw;
        }
        catch (Exception exception)
        {
            lease.Dispose();
            throw SetupFailure.Wrap("prepare", exception);
        }
    }

    private static async Task<SetupTransaction> BeginOwnedOperationAsync(string operation, string requesterSid,
        NetworkSetupPackage package, CancellationToken token, SetupHost host, IDisposable lease
#if SENSOR_SETUP
        , Func<Task>? reportPawnIoPending
#endif
    )
    {
        host.EnsureOwnedOrAbsent();
        if (operation != "install"
#if COLLECTION_SETUP
            && operation != "enable"
#endif
           )
            return PrepareExistingOperation(operation, requesterSid, host, lease, token);

        await PrepareInstallAsync(host, token
#if SENSOR_SETUP
            , reportPawnIoPending
#endif
        ).ConfigureAwait(false);
        var state = host.CaptureState();
        var complete = IsInstallationComplete(host.InstallDirectory, state.Exists);
        var registration = host.CaptureRegistration();
#if COLLECTION_SETUP
        if (operation == "enable" && state.Exists && complete &&
            CollectionPackageMatches(host.InstallDirectory, package.Manifest.Helper.Sha256) &&
            host.ReadCollectionUsers(host.InstallDirectory).Contains(requesterSid))
            return EnableExistingCollection(state, lease, host, token);
#endif
        return Install(requesterSid, package, state, registration, lease, token, !complete, host);
    }

    private static SetupTransaction PrepareExistingOperation(string operation, string requesterSid, SetupHost host,
        IDisposable lease, CancellationToken token)
    {
        var state = host.CaptureState();
#if COLLECTION_SETUP
        if (operation is "disable" or "clear")
            return PrepareCollectionMaintenance(operation, requesterSid, state, lease, host, token);

        // Like the installed helper's --uninstall command, app uninstall is an administrator-approved
        // all-users removal. It must also handle retained history after the authorization policy is gone.
        if (operation is not ("uninstall" or "uninstall-and-clear")) RequireCollectionUser(host, requesterSid);
        return PrepareRemoval(state, lease, host, operation is "remove-and-clear" or "uninstall-and-clear");
#else
        return PrepareRemoval(state, lease, host);
#endif
    }

#if SENSOR_SETUP
    private static Task PrepareInstallAsync(SetupHost host, CancellationToken token, Func<Task>? reportPawnIoPending)
#else
    private static Task PrepareInstallAsync(SetupHost host, CancellationToken token)
#endif
    {
        token.ThrowIfCancellationRequested();
        RecoverPendingSwap(host.InstallDirectory);
#if SENSOR_SETUP
        return host.EnsureSensorPrerequisite(host.InstallDirectory, reportPawnIoPending, token);
#else
        return Task.CompletedTask;
#endif
    }

    private static bool IsInstallationComplete(string directory, bool serviceExists)
    {
        if (Directory.Exists(directory))
        {
#if COLLECTION_SETUP
            if (serviceExists && InstalledFiles.IsLegacyCollection(directory)) return false;
#endif
            InstalledFiles.Validate(directory, true, out var complete);
            return complete;
        }

        if (serviceExists) throw new UnauthorizedAccessException("Missing owned service installation.");
        return true;
    }

#if COLLECTION_SETUP
    internal static bool CollectionPackageMatches(string directory, string expectedHelperHash)
    {
        using var helper = File.OpenRead(Path.Combine(directory, SetupPaths.SetupExecutableName));
        return Convert.ToHexString(SHA256.HashData(helper)).Equals(expectedHelperHash, StringComparison.OrdinalIgnoreCase);
    }

    internal static SetupTransaction EnableExistingCollection(NativeService.ServiceState state, IDisposable lease,
        SetupHost host, CancellationToken token)
    {
        var granted = false;
        var serviceChanged = false;
        return SetupTransaction.Start(() =>
        {
            SetupFailure.At("service", () => granted = host.GrantCollectionCounterAccess());
            serviceChanged = true;
            if (granted && state.WasRunning)
                SetupFailure.At("stop", () => host.StopOwnedIfRunning(token));
            SetupFailure.At("service", () => host.SetCollectionAutomatic(true));
            SetupFailure.At("service", () => host.StartAndVerify(token));
        }, () =>
        {
            try
            {
                if (granted)
                {
                    try { host.StopOwnedIfRunning(CancellationToken.None); }
                    finally { host.RevokeCollectionCounterAccess(); }
                }
            }
            finally
            {
                if (serviceChanged) host.RestoreService(state, CancellationToken.None);
            }
        }, () => { }, lease);
    }

    private static SetupTransaction PrepareCollectionMaintenance(string operation, string requesterSid,
        NativeService.ServiceState state, IDisposable lease, SetupHost host, CancellationToken token)
    {
        if (!state.Exists) throw new InvalidOperationException("Collection service is missing.");
        RequireCollectionUser(host, requesterSid);
        return SetupTransaction.Start(() => { }, () => { }, () =>
        {
            if (operation == "disable")
            {
                try
                {
                    SetupFailure.At("service", () => host.SetCollectionAutomatic(false));
                    SetupFailure.At("stop", () => host.StopOwnedIfRunning(token));
                }
                catch
                {
                    host.RestoreService(state, CancellationToken.None);
                    throw;
                }
                return;
            }

            host.SetCollectionAutomatic(false);
            try
            {
                host.StopOwnedIfRunning(token);
                host.ClearCollectionData();
            }
            finally
            {
                host.RestoreService(state with { WasRunning = state.WasRunning || state.StartType == 2 },
                    CancellationToken.None);
            }
        }, lease);
    }

    private static void RequireCollectionUser(SetupHost host, string requesterSid)
    {
        if (!host.ReadCollectionUsers(host.InstallDirectory).Contains(requesterSid))
            throw new UnauthorizedAccessException("The requesting account is not provisioned.");
    }

    internal static IReadOnlyCollection<string> ReadCollectionUsers(string directory)
    {
        if (!InstalledFiles.IsLegacyCollection(directory)) InstalledFiles.Validate(directory);
        return AuthorizationPolicy.Load(Path.Combine(directory, SetupPaths.PolicyFileName));
    }
#endif

    internal static async Task RemoveAsync(CancellationToken token, SetupHost? host = null)
    {
        host ??= new SetupHost();
        host.PrepareParent();
        using var lease = await host.AcquireLock(host.InstallDirectory, token).ConfigureAwait(false);
        host.EnsureOwnedOrAbsent();
        await using var transaction = PrepareRemoval(host.CaptureState(), null, host);
        await transaction.CommitAsync(token).ConfigureAwait(false);
    }

    internal static async Task RevokeAsync(string sid, CancellationToken token, SetupHost? host = null)
    {
        sid = AuthorizationPolicy.ValidateSid(sid);
        host ??= new SetupHost();
        host.PrepareParent();
        var lease = await host.AcquireLock(host.InstallDirectory, token).ConfigureAwait(false);
        try
        {
            host.EnsureOwnedOrAbsent();
            var state = host.CaptureState();
            var policy = RequireRevocationPolicy(host, state);
            var users = AuthorizationPolicy.RemoveAuthorizedUser(AuthorizationPolicy.Load(policy), sid);
            if (users.Count == 0)
            {
                await using var remove = PrepareRemoval(state, lease, host);
                lease = null!;
                await remove.CommitAsync(token).ConfigureAwait(false);
                return;
            }

            UpdateRevocationPolicy(host, state, policy, users, token);
        }
        // Ownership transfer sets lease to null before this finally runs.
        // ReSharper disable once ConditionalAccessQualifierIsNonNullableAccordingToAPIContract
        finally
        {
            lease?.Dispose();
        }
    }

    private static string RequireRevocationPolicy(SetupHost host, NativeService.ServiceState state)
    {
        if (!Directory.Exists(host.InstallDirectory) || !state.Exists)
            throw new UnauthorizedAccessException("Missing owned service installation.");
        InstalledFiles.Validate(host.InstallDirectory);
        _ = host.CaptureRegistration();
        return Path.Combine(host.InstallDirectory, SetupPaths.PolicyFileName);
    }

    private static void UpdateRevocationPolicy(SetupHost host, NativeService.ServiceState state,
        string policy, IReadOnlyCollection<string> users, CancellationToken token)
    {
        var replacement = StagingPath("revoke-policy", host.InstallDirectory);
        var backup = StagingPath("revoke-backup", host.InstallDirectory);
        AuthorizationPolicy.Save(replacement, users);
        RevocationTransaction.Execute(state, replacement, policy, backup,
            () => host.CreateOrUpdateOwned(users),
            () => host.StopOwnedIfRunning(token),
            () => host.StartAndVerify(token),
            () => host.StopOwnedIfRunning(CancellationToken.None),
            () => host.RestoreService(state, CancellationToken.None),
            (source, destination) => AuthorizationPolicy.Save(destination, AuthorizationPolicy.Load(source)));
    }

    private static SetupTransaction Install(string sid, NetworkSetupPackage package, NativeService.ServiceState state,
        Dictionary<string, object>? registration, IDisposable lease, CancellationToken token, bool preserveBackup,
        SetupHost host)
    {
        AuthorizationPolicy.ValidateSid(sid);
        var existing = Directory.Exists(host.InstallDirectory);
        var serviceExecutable = Path.Combine(host.InstallDirectory, SetupPaths.ServiceExecutableName);
        if (File.Exists(serviceExecutable))
            ValidateUpgrade(FileVersionInfo.GetVersionInfo(serviceExecutable).FileVersion,
                package.Manifest.Version);
        else if (registration?.GetValueOrDefault("DisplayVersion") is string version)
            ValidateUpgrade(version, package.Manifest.Version);
        var stage = StagingPath("staging", host.InstallDirectory);
        if (Directory.Exists(stage) || File.Exists(stage)) throw new IOException("Staging path already exists.");
        var backup = PendingSwapPath(host.InstallDirectory);
        var backedUp = false;
        var swapped = false;
        var stopped = false;
        var serviceChanged = false;
        var registrationChanged = false;
#if COLLECTION_SETUP
        Action? restoreCollectionAccess = null;
        var counterAccessGranted = false;
#endif

        void Rollback()
        {
            if (serviceChanged) host.StopOwnedIfRunning(CancellationToken.None);
            RollbackInstallFiles(host.InstallDirectory, backedUp ? backup : null, stage, swapped, () =>
            {
#if COLLECTION_SETUP
                try
                {
                    try { restoreCollectionAccess?.Invoke(); }
                    finally { if (counterAccessGranted) host.RevokeCollectionCounterAccess(); }
                }
                finally
                {
#endif
                if (stopped || serviceChanged) host.RestoreService(state, CancellationToken.None);
                if (registrationChanged) host.RestoreRegistration(registration);
#if COLLECTION_SETUP
                }
#endif
            });
        }

        void BackUpCurrentInstallation()
        {
            if (!existing) return;
            SetupFailure.At("swap", () =>
            {
                // A previous interruption after the swap can leave a second copy. Keep it for diagnosis.
                QuarantinePendingSwap(host.InstallDirectory);
                Directory.Move(host.InstallDirectory, backup);
                backedUp = true;
            });
        }

        void ActivateReplacement(IReadOnlyCollection<string> users)
        {
            serviceChanged = true;
            SetupFailure.At("service", () => host.CreateOrUpdateOwned(users));
#if COLLECTION_SETUP
            SetupFailure.At("protect", () => restoreCollectionAccess = host.ProvisionCollectionData(users));
            SetupFailure.At("service", () => counterAccessGranted = host.GrantCollectionCounterAccess());
            SetupFailure.At("service", () => host.SetCollectionAutomatic(true));
#endif
            ProvisionLogs(host, sid);
            SetupFailure.At("service", () => host.StartAndVerify(token));
            registrationChanged = true;
            SetupFailure.At("registration", host.WriteRegistration);
        }

        return SetupTransaction.Start(() =>
        {
            token.ThrowIfCancellationRequested();
            var users =
#if COLLECTION_SETUP
                host.StageCollection(host, stage, package, existing, sid);
#else
                PrepareStaging(host, stage, package, existing, sid);
#endif
            token.ThrowIfCancellationRequested();
            // Mark before the native call: it can stop successfully and then throw while waiting for status.
            stopped = true;
            SetupFailure.At("stop", () => host.StopOwnedIfRunning(token));
            BackUpCurrentInstallation();
            SetupFailure.At("swap", () => Directory.Move(stage, host.InstallDirectory));
            swapped = true;
            ActivateReplacement(users);
        }, Rollback, () =>
        {
            if (backedUp)
                FinishSwap(backup, StagingPath(preserveBackup ? "quarantine" : "backup", host.InstallDirectory),
                    preserveBackup);
        }, lease);
    }

    internal static IReadOnlyCollection<string> PrepareStaging(SetupHost host, string stage, NetworkSetupPackage package,
        bool existing, string sid)
    {
        IReadOnlyCollection<string> users = [];
        var policy = Path.Combine(host.InstallDirectory, SetupPaths.PolicyFileName);
        SetupFailure.At("policy", () => users = AuthorizationPolicy.AddAuthorizedUser(
            existing ? AuthorizationPolicy.Load(policy) : [], sid));
        // The protected parent prevents an unelevated process from replacing staging paths during extraction.
        package.ArchiveStream.Position = 0;
        SetupFailure.At("archive", () => PackageExtraction.ExtractServiceArchive(package.ArchiveStream, stage));
        CopySetupHelper(package, stage);
        SetupFailure.At("policy",
            () => AuthorizationPolicy.Save(Path.Combine(stage, SetupPaths.PolicyFileName), users));
        SetupFailure.At("protect", () => ProtectTree(stage));
        SetupFailure.At("inventory", () => InstalledFiles.Write(stage));
        SetupFailure.At("inventory", () => InstalledFiles.Validate(stage));
        SetupFailure.At("verify", () => host.VerifyPublisher(Path.Combine(stage, SetupPaths.ServiceExecutableName)));
        return users;
    }

    private static void CopySetupHelper(NetworkSetupPackage package, string stage)
    {
        package.HelperStream.Position = 0;
        using var output = ProtectedInstallation.CreateFile(Path.Combine(stage, SetupPaths.SetupExecutableName),
            FileMode.CreateNew, FileAccess.Write, FileShare.None);
        SetupFailure.At("helper", () => package.HelperStream.CopyTo(output));
    }

    private static void ProvisionLogs(SetupHost host, string sid)
    {
        try
        {
            host.ProvisionLogs(sid);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Logging must not block service installation; the app retains its per-user fallback.
            Trace.TraceWarning("Logging.SharedProvisionFailed: {0}", exception);
        }
    }

    private static SetupTransaction PrepareRemoval(NativeService.ServiceState state, IDisposable? lease, SetupHost host
#if COLLECTION_SETUP
        , bool clearHistory = false
#endif
    )
    {
        var pending = PendingSwapPath(host.InstallDirectory);
        var root = FindRemovalRoot(host.InstallDirectory, pending, state.Exists);
        var hasExtraBackup = ValidateRemovalFiles(host.InstallDirectory, pending, root);
        _ = host.CaptureRegistration();

        // No mutation until the requesting client acknowledges the all-users removal.
        return SetupTransaction.Start(() => { }, () => { }, () =>
        {
#if COLLECTION_SETUP
            if (clearHistory) ClearHistoryForRemoval(state, host);
#endif
            host.StopAndDeleteOwned(CancellationToken.None);
#if COLLECTION_SETUP
            host.RevokeCollectionCounterAccess();
#endif
            if (hasExtraBackup) QuarantinePendingSwap(host.InstallDirectory);
            RetireRemovedFiles(root, host);
        }, lease);
    }

#if COLLECTION_SETUP
    internal static void ClearHistoryForRemoval(NativeService.ServiceState state, SetupHost host)
    {
        if (!state.Exists)
        {
            host.ClearCollectionData();
            return;
        }
        host.SetCollectionAutomatic(false);
        try
        {
            host.StopOwnedIfRunning(CancellationToken.None);
            host.ClearCollectionData();
        }
        catch
        {
            host.RestoreService(state, CancellationToken.None);
            throw;
        }
    }
#endif

    private static bool ValidateRemovalFiles(string directory, string pending, string? root)
    {
        var hasExtraBackup = root == directory && Directory.Exists(pending);
        ValidateRemovalRoot(root);
        if (hasExtraBackup) InstalledFiles.Validate(pending, true, out _);
        return hasExtraBackup;
    }

    private static void ValidateRemovalRoot(string? root)
    {
        if (root is not null) InstalledFiles.Validate(root, true, out _);
    }

    private static void RetireRemovedFiles(string? root, SetupHost host)
    {
        if (root is null)
        {
            host.RestoreRegistration(null);
            return;
        }

        InstalledFiles.Validate(root, true, out _);
        RetireInstallation(root, StagingPath("removed", host.InstallDirectory),
            DeleteInstallation, () => host.RestoreRegistration(null));
    }

    internal static string? FindRemovalRoot(string installDirectory, string pending, bool serviceExists)
    {
        if (Directory.Exists(installDirectory)) return installDirectory;
        if (Directory.Exists(pending)) return pending;
        if (serviceExists) throw new UnauthorizedAccessException("Missing owned service installation.");
        return null;
    }

    internal static string StagingPath(string kind, string? installDirectory = null)
    {
        return SiblingPath(installDirectory ?? SetupPaths.InstallDirectory, $"{kind}-{Guid.NewGuid():N}");
    }

    internal static string PendingSwapPath(string installDirectory)
    {
        return SiblingPath(installDirectory, "pending-swap");
    }

    private static string SiblingPath(string installDirectory, string suffix)
    {
        return Path.Combine(Path.GetDirectoryName(installDirectory)!,
#if COLLECTION_SETUP
            $".Collection-{suffix}");
#elif SENSOR_SETUP
            $".SensorMonitor-{suffix}");
#else
            $".NetworkMonitor-{suffix}");
#endif
    }

    internal static void RecoverPendingSwap(string installDirectory)
    {
        var pending = PendingSwapPath(installDirectory);
        if (Directory.Exists(installDirectory) || !Directory.Exists(pending)) return;
        ValidatePendingSwap(pending);
        Directory.Move(pending, installDirectory);
    }

    private static void QuarantinePendingSwap(string installDirectory)
    {
        var pending = PendingSwapPath(installDirectory);
        if (!Directory.Exists(pending)) return;
        ValidatePendingSwap(pending);
        Directory.Move(pending, StagingPath("quarantine", installDirectory));
    }

    private static void ValidatePendingSwap(string pending)
    {
#if COLLECTION_SETUP
        if (InstalledFiles.IsLegacyCollection(pending)) return;
#endif
        InstalledFiles.Validate(pending, true, out _);
    }

    internal static void FinishSwap(string pending, string retired, bool preserve, Action<string>? cleanup = null)
    {
        try
        {
            Directory.Move(pending, retired);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Network.InstallationBackupRetained: {0}", exception);
            return;
        }

        if (!preserve) CleanupRetired(retired, cleanup ?? DeleteTree);
    }

    internal static void ValidateUpgrade(string? installed, string requested)
    {
        if (!Version.TryParse(installed, out var previous) || !Version.TryParse(requested, out var next))
            throw new InvalidDataException("Cannot verify installed service version.");

        static Version Normalize(Version value)
        {
            return new Version(value.Major, value.Minor, Math.Max(0, value.Build), Math.Max(0, value.Revision));
        }

        if (Normalize(previous) > Normalize(next))
            throw new InvalidOperationException("A newer network service is installed; setup cannot downgrade it.");
    }

    internal static async Task<IDisposable> AcquireLockAsync(string installDirectory, CancellationToken token)
    {
        var path = Path.Combine(Path.GetDirectoryName(installDirectory)!,
#if COLLECTION_SETUP
            ".collection-setup.lock");
#elif SENSOR_SETUP
            ".sensor-setup.lock");
#else
            ".network-setup.lock");
#endif
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(path)) ProtectedInstallation.Check(new FileInfo(path));
            try
            {
                return ProtectedInstallation.CreateFile(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch (IOException)
            {
                await Task.Delay(100, token).ConfigureAwait(false);
            }
        }
    }

    internal static void ProtectTree(string root)
    {
        // New children inherit this ACL at creation; explicitly pin owners and remove unexpected ACEs too.
        new DirectoryInfo(root).SetAccessControl(ProtectedInstallation.Security());
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        var count = 0;
        while (pending.TryPop(out var directory))
            ProtectChildren(directory, pending, ref count);
    }

    private static void ProtectChildren(DirectoryInfo parent, Stack<DirectoryInfo> pending, ref int count)
    {
        foreach (var item in parent.EnumerateFileSystemInfos())
        {
            ValidateStagingEntry(item, ++count);
            if (item is DirectoryInfo child)
            {
                child.SetAccessControl(ProtectedInstallation.Security());
                pending.Push(child);
            }
            else
            {
                ProtectFile((FileInfo)item);
            }
        }
    }

    private static void ValidateStagingEntry(FileSystemInfo item, int count)
    {
        if (count > 4096 || (item.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Invalid staging tree.");
    }

    private static void ProtectFile(FileInfo file)
    {
        var security = new FileSecurity();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        security.SetAccessRuleProtection(true, false);
        foreach (var (sid, rights) in new[]
                 {
                     (WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl),
                     (WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl),
                     (WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute)
                 })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), rights,
                AccessControlType.Allow));
        file.SetAccessControl(security);
    }

    private static void DeleteTree(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (var item in ProtectedInstallation.Tree(path).OrderByDescending(item => item.FullName.Length))
            DeleteEntry(item);
    }

    internal static void RetireInstallation(string root, string retired, Action<string> cleanup,
        Action? afterMove = null)
    {
        // Vacate the canonical path before cleanup can leave a partial inventory behind.
        Directory.Move(root, retired);
        afterMove?.Invoke();
        CleanupRetired(retired, cleanup);
    }

    internal static void RollbackInstallFiles(string root, string? backup, string stage, bool swapped,
        Action restoreState, Action<string>? cleanup = null)
    {
        try
        {
            if (swapped) Directory.Move(root, stage);
            if (backup is not null) Directory.Move(backup, root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var location = backup is null ? "" : $" Previous installation: {backup}.";
            var error = new IOException($"Could not restore the installation at {root}.{location}", exception);
            Trace.TraceError("WinMon setup rollback failed: {0}", error);
            throw error;
        }

        restoreState();
        CleanupRetired(stage, cleanup ?? DeleteTree);
    }

    private static void CleanupRetired(string retired, Action<string> cleanup)
    {
        try
        {
            cleanup(retired);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("WinMon setup cleanup deferred for {0}: {1}", retired, exception);
        }
    }

    private static void DeleteInstallation(string root)
    {
        var tree = InstalledFiles.Validate(root, true, out _);
        foreach (var item in tree.OrderByDescending(item => item.FullName.Length))
            try
            {
                DeleteEntry(item);
            }
            catch (IOException) when (CanDeferDeletion(root, item))
            {
                DeferDeletion(item);
            }
    }

    private static void DeleteEntry(FileSystemInfo item)
    {
        if (item is DirectoryInfo directory) directory.Delete();
        else ((FileInfo)item).Delete();
    }

    private static bool CanDeferDeletion(string root, FileSystemInfo item)
    {
        return string.Equals(Environment.ProcessPath, SetupPaths.InstalledSetupExecutable,
                   StringComparison.OrdinalIgnoreCase) &&
               (item is DirectoryInfo || string.Equals(item.FullName,
                   Path.Combine(root, SetupPaths.SetupExecutableName), StringComparison.OrdinalIgnoreCase));
    }

    private static void DeferDeletion(FileSystemInfo item)
    {
        if (!MoveFileEx(item.FullName, null, 4)) throw new Win32Exception(Marshal.GetLastWin32Error());
        RestartRequired = true;
    }

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string existing, string? destination, uint flags);
}

internal static class RevocationTransaction
{
    internal static void Execute(NativeService.ServiceState state, string replacement, string policy, string backup,
        Action update, Action stop, Action start, Action stopForRollback, Action restore,
        Action<string, string> copyPolicy)
    {
        var replaced = false;
        var rolledBack = false;
        var committed = false;
        try
        {
            File.Replace(replacement, policy, backup);
            replaced = true;
            update();
            // Any process started from this point reads the replacement policy.
            stop();
            if (state.WasRunning) start();
            committed = true;
        }
        catch (Exception failure)
        {
            try
            {
                if (replaced)
                {
                    copyPolicy(backup, replacement);
                    File.Replace(replacement, policy, null);
                    stopForRollback();
                    restore();
                }

                rolledBack = true;
            }
            catch (Exception rollbackFailure)
            {
                throw new AggregateException("Revocation and rollback failed; recovery policy was retained.", failure,
                    rollbackFailure);
            }

            throw;
        }
        finally
        {
            if (File.Exists(replacement)) File.Delete(replacement);
            if ((committed || rolledBack) && File.Exists(backup)) File.Delete(backup);
        }
    }
}

internal sealed class SetupTransaction : IAsyncDisposable
{
    private readonly Action _rollback;
    private readonly Action _commit;
    private readonly IDisposable? _lease;
    private bool _committed;
    private bool _disposed;

    private SetupTransaction(Action rollback, Action commit, IDisposable? lease)
    {
        _rollback = rollback;
        _commit = commit;
        _lease = lease;
    }

    internal static SetupTransaction Start(Action deploy, Action rollback, Action commit, IDisposable? lease = null)
    {
        try
        {
            deploy();
            return new SetupTransaction(rollback, commit, lease);
        }
        catch (Exception failure)
        {
            try
            {
                rollback();
            }
            catch (Exception rollbackFailure)
            {
                throw new AggregateException("Setup and rollback failed; protected recovery files were retained.",
                    failure, rollbackFailure);
            }
            finally
            {
                lease?.Dispose();
            }

            throw;
        }
    }

    internal Task CommitAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_disposed || _committed) throw new InvalidOperationException("Setup transaction already ended.");
        // Once acknowledged, cleanup failure must not roll back a healthy installation or recreate removed files.
        _committed = true;
        _commit();
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        try
        {
            if (!_committed) _rollback();
        }
        finally
        {
            _lease?.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}

internal sealed class SetupFailure(string phase, int errorCode, Exception? innerException = null)
    : Exception("Network setup failed.", innerException)
{
    internal string Phase { get; } = phase;
    internal int ErrorCode { get; } = errorCode == 0 ? unchecked((int)0x80004005) : errorCode;

    internal static SetupFailure Wrap(string phase, Exception exception)
    {
        return exception is SetupFailure failure
            ? failure
            : new SetupFailure(phase,
                exception is Win32Exception win32 ? win32.NativeErrorCode : exception.HResult,
                exception);
    }

    internal static void At(string phase, Action action)
    {
        try
        {
            action();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw Wrap(phase, exception);
        }
    }

    internal static SetupFailure From(Exception exception)
    {
        if (exception is AggregateException aggregate &&
            aggregate.Flatten().InnerExceptions.OfType<SetupFailure>().FirstOrDefault() is { } staged) return staged;
        while (exception is AggregateException aggregateFailure && aggregateFailure.InnerExceptions.Count == 1)
            exception = aggregateFailure.InnerException!;
        return exception is SetupFailure failure ? failure : Wrap("unknown", exception);
    }
}
