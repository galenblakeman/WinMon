using MonCore.Windows.Diagnostics;
using MonCore.Windows.Monitoring;

namespace WinMon.NetworkSetup;

// Per-run OS boundaries keep transaction tests away from the installed service and registration.
internal sealed record SetupHost
{
    internal string InstallDirectory { get; init; } = SetupPaths.InstallDirectory;
    internal Action PrepareParent { get; init; } = ProtectedInstallation.PrepareParent;
    internal Func<string, CancellationToken, Task<IDisposable>> AcquireLock { get; init; } =
        SetupService.AcquireLockAsync;
#if SENSOR_SETUP
    internal Func<string, Func<Task>?, CancellationToken, Task> EnsureSensorPrerequisite { get; init; } =
        PawnIoInstaller.EnsureInstalledAsync;
#endif
    internal Action EnsureOwnedOrAbsent { get; init; } = NativeService.EnsureOwnedOrAbsent;
#if COLLECTION_SETUP
    internal Func<string, IReadOnlyCollection<string>> ReadCollectionUsers { get; init; } =
        SetupService.ReadCollectionUsers;
    internal Action<bool> SetCollectionAutomatic { get; init; } = NativeService.SetAutomatic;
    internal Action ClearCollectionData { get; init; } = CollectionData.Clear;
    internal Func<bool> GrantCollectionCounterAccess { get; init; } = CollectionCounterAccess.Grant;
    internal Action RevokeCollectionCounterAccess { get; init; } = CollectionCounterAccess.Revoke;
    internal Func<IReadOnlyCollection<string>, Action> ProvisionCollectionData { get; init; } = CollectionData.Provision;
    internal Func<SetupHost, string, NetworkSetupPackage, bool, string, IReadOnlyCollection<string>> StageCollection
    { get; init; } = SetupService.PrepareStaging;
#endif
    internal Func<NativeService.ServiceState> CaptureState { get; init; } = NativeService.CaptureState;
    internal Action<CancellationToken> StopOwnedIfRunning { get; init; } = NativeService.StopOwnedIfRunning;
    internal Action<IReadOnlyCollection<string>> CreateOrUpdateOwned { get; init; } = NativeService.CreateOrUpdateOwned;
    internal Action<CancellationToken> StartAndVerify { get; init; } = NativeService.StartAndVerify;

    internal Action<NativeService.ServiceState, CancellationToken> RestoreService { get; init; } =
        NativeService.Restore;

    internal Action<CancellationToken> StopAndDeleteOwned { get; init; } = NativeService.StopAndDeleteOwned;
    internal Func<Dictionary<string, object>?> CaptureRegistration { get; init; } = SetupRegistration.Capture;
    internal Action WriteRegistration { get; init; } = SetupRegistration.Write;
    internal Action<Dictionary<string, object>?> RestoreRegistration { get; init; } = SetupRegistration.Restore;
    internal Action<string> VerifyPublisher { get; init; } = NetworkSetupPackage.VerifyPublisher;
    internal Action<string> ProvisionLogs { get; init; } = LogDirectories.Provision;
}
