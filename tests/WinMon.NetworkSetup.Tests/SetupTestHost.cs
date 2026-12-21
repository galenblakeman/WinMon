using System.Reflection;
using System.Security.Cryptography;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

// Linked into every setup test project. Fixtures override only the boundaries they expect,
// so a regression that runs past them fails instead of touching the real SCM, registry or ACLs.
internal static class SetupTestHost
{
    internal static SetupHost Guarded => new()
    {
        InstallDirectory = Path.Combine(Path.GetTempPath(), $"WinMon-guarded-{Guid.NewGuid():N}", "install"),
        PrepareParent = () => throw Unexpected(),
        AcquireLock = (_, _) => throw Unexpected(),
#if SENSOR_SETUP
        EnsureSensorPrerequisite = (_, _, _) => throw Unexpected(),
#endif
        EnsureOwnedOrAbsent = () => throw Unexpected(),
#if COLLECTION_SETUP
        ReadCollectionUsers = _ => throw Unexpected(),
        SetCollectionAutomatic = _ => throw Unexpected(),
        ClearCollectionData = () => throw Unexpected(),
        GrantCollectionCounterAccess = () => throw Unexpected(),
        RevokeCollectionCounterAccess = () => throw Unexpected(),
        ProvisionCollectionData = _ => throw Unexpected(),
        StageCollection = (_, _, _, _, _) => throw Unexpected(),
#endif
        CaptureState = () => throw Unexpected(),
        StopOwnedIfRunning = _ => throw Unexpected(),
        CreateOrUpdateOwned = _ => throw Unexpected(),
        StartAndVerify = _ => throw Unexpected(),
        RestoreService = (_, _) => throw Unexpected(),
        StopAndDeleteOwned = _ => throw Unexpected(),
        CaptureRegistration = () => throw Unexpected(),
        WriteRegistration = () => throw Unexpected(),
        RestoreRegistration = _ => throw Unexpected(),
        VerifyPublisher = _ => throw Unexpected(),
        ProvisionLogs = _ => throw Unexpected()
    };

    // Production opens only signed packages. This owned fixture is never trusted as executable code,
    // and no publisher-verification bypass exists in the production entry point.
    internal static NetworkSetupPackage OwnedPackage(string helper, string archive, string? version = null)
    {
        var manifest = new NetworkSetupManifest(1,
            version ?? typeof(SetupService).Assembly.GetName().Version!.ToString(3), "win-x64",
            NetworkSetupWire.Version,
            new(SetupPaths.SetupExecutableName, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(helper))),
                new FileInfo(helper).Length),
            new(SetupPaths.Package.ArchiveFileName, "", 1));
        return (NetworkSetupPackage)typeof(NetworkSetupPackage)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
            .Invoke([manifest, File.OpenRead(helper), File.OpenRead(archive)]);
    }

    private static AssertionException Unexpected()
    {
        return new AssertionException("Unexpected setup host boundary.");
    }
}
