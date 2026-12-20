using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.NetworkSetup;

namespace WinMon.CollectionSetup.Tests;

[Category("Integration")]
[Category("Elevated")]
[Explicit("Uses isolated administrator-owned installation trees; never touches installed services or history.")]
public sealed class LegacyCollectionRecoveryTests
{
    private const string User = "S-1-5-21-1-2-3-1001";
    private const string PreviousUser = "S-1-5-21-1-2-3-1002";

    [TestCase(true)]
    [TestCase(false)]
    public async Task RepairPreservesHistoryAndOldFilesAcrossCommitOrRollback(bool commit)
    {
        using var fixture = new Installation();
        await using (var transaction = await fixture.BeginAsync("install"))
        {
            Assert.That(File.Exists(Path.Combine(fixture.Install, InstalledFiles.FileName)), Is.True);
            Assert.That(AuthorizationPolicy.Load(Path.Combine(fixture.Install, SetupPaths.PolicyFileName)),
                Is.EquivalentTo(new[] { User, PreviousUser }));
            Assert.That(fixture.Running, Is.True);
            if (commit) await transaction.CommitAsync(default);
        }
        Assert.That(File.ReadAllText(fixture.History), Is.EqualTo("retained history"));
        Assert.That(File.Exists(Path.Combine(fixture.Install, "unsigned-local-test.txt")), Is.EqualTo(!commit));
        if (commit)
        {
            var backup = Directory.GetDirectories(fixture.Root, ".Collection-quarantine-*").Single();
            Assert.That(File.ReadAllText(Path.Combine(backup, "old-extra.txt")), Is.EqualTo("keep this too"));
            Assert.That(InstalledFiles.IsLegacyCollection(backup), Is.True);
        }
        else
        {
            Assert.That(fixture.Restored, Is.True);
            Assert.That(InstalledFiles.IsLegacyCollection(fixture.Install), Is.True);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task EnablingTheSamePackageSkipsReplacementAndRollsBackIfNotAcknowledged(bool commit)
    {
        using var fixture = new Installation();
        await fixture.InstallAndDisableAsync();
        var stages = fixture.Stages;
        var stops = fixture.Stops;
        await using (var transaction = await fixture.BeginAsync("enable"))
        {
            Assert.That(fixture.Running, Is.True);
            Assert.That(fixture.Automatic, Is.True);
            Assert.That(fixture.Stages, Is.EqualTo(stages));
            Assert.That(fixture.Stops, Is.EqualTo(stops));
            if (commit) await transaction.CommitAsync(default);
        }
        Assert.That(fixture.Running, Is.EqualTo(commit));
        Assert.That(fixture.Automatic, Is.EqualTo(commit));
        Assert.That(File.ReadAllText(fixture.History), Is.EqualTo("retained history"));
    }

    [TestCase("repair")]
    [TestCase("different-helper")]
    [TestCase("new-user")]
    public async Task RepairOrChangedPackageOrAccountStillUsesTheFullInstall(string reason)
    {
        using var fixture = new Installation();
        await fixture.InstallAndDisableAsync();
        if (reason == "different-helper")
            File.AppendAllText(Path.Combine(fixture.Install, SetupPaths.SetupExecutableName), "changed");
        var user = reason == "new-user" ? "S-1-5-21-1-2-3-1003" : User;
        var stages = fixture.Stages;
        await using var transaction = await fixture.BeginAsync(reason == "repair" ? "install" : "enable", user);
        await transaction.CommitAsync(default);
        Assert.That(fixture.Stages, Is.EqualTo(stages + 1));
        Assert.That(AuthorizationPolicy.Load(Path.Combine(fixture.Install, SetupPaths.PolicyFileName)), Does.Contain(user));
        Assert.That(File.ReadAllText(fixture.History), Is.EqualTo("retained history"));
    }

    [Test]
    public async Task FailedFastEnableRestoresDisabledStateWithoutReplacingFiles()
    {
        using var fixture = new Installation();
        await fixture.InstallAndDisableAsync();
        fixture.FailStart = true;
        var stages = fixture.Stages;
        var error = Assert.ThrowsAsync<SetupFailure>(() => fixture.BeginAsync("enable"))!;
        Assert.That(error.Phase, Is.EqualTo("service"));
        Assert.That(fixture.Running, Is.False);
        Assert.That(fixture.Automatic, Is.False);
        Assert.That(fixture.Stages, Is.EqualTo(stages));
        Assert.That(File.ReadAllText(fixture.History), Is.EqualTo("retained history"));
    }

    [Test]
    public void FailedRepairRestoresTheLegacyTreeAndPreviousService()
    {
        using var fixture = new Installation { FailStart = true };
        var error = Assert.ThrowsAsync<SetupFailure>(() => fixture.BeginAsync("install"))!;
        Assert.That(error.Phase, Is.EqualTo("service"));
        Assert.That(fixture.Restored, Is.True);
        Assert.That(InstalledFiles.IsLegacyCollection(fixture.Install), Is.True);
        Assert.That(File.ReadAllText(fixture.History), Is.EqualTo("retained history"));
    }

    [Test]
    public async Task LegacyCollectorCanBeDisabledWithoutRepairOrHistoryLoss()
    {
        using var fixture = new Installation();
        await using var transaction = await fixture.BeginAsync("disable");
        Assert.That(fixture.Running, Is.True);
        await transaction.CommitAsync(default);
        Assert.That(fixture.Running, Is.False);
        Assert.That(fixture.Automatic, Is.False);
        Assert.That(File.ReadAllText(fixture.History), Is.EqualTo("retained history"));
        Assert.That(InstalledFiles.IsLegacyCollection(fixture.Install), Is.True);
    }

    [TestCase("missing-marker")]
    [TestCase("wrong-marker")]
    [TestCase("untrusted-writer")]
    [TestCase("missing-service")]
    [TestCase("bad-inventory")]
    public void RepairRejectsUnrecognizedOrUnprotectedTreesBeforeStoppingTheService(string damage)
    {
        using var fixture = new Installation();
        var marker = Path.Combine(fixture.Install, "unsigned-local-test.txt");
        switch (damage)
        {
            case "missing-marker": File.Delete(marker); break;
            case "wrong-marker": File.WriteAllText(marker, "not a developer installation"); break;
            case "untrusted-writer":
                var file = new FileInfo(marker);
                var access = file.GetAccessControl();
                access.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                    new System.Security.Principal.SecurityIdentifier("S-1-5-32-545"),
                    System.Security.AccessControl.FileSystemRights.Write,
                    System.Security.AccessControl.AccessControlType.Allow));
                file.SetAccessControl(access);
                break;
            case "missing-service": fixture.ServiceExists = false; break;
            case "bad-inventory": File.WriteAllText(Path.Combine(fixture.Install, InstalledFiles.FileName), "{}"); break;
        }
        Assert.ThrowsAsync<SetupFailure>(() => fixture.BeginAsync("install"));
        Assert.That(fixture.Stopped, Is.False);
        Assert.That(File.ReadAllText(fixture.History), Is.EqualTo("retained history"));
    }

    [Test]
    public async Task InterruptedLegacySwapCanBeRecoveredAndRepaired()
    {
        using var fixture = new Installation();
        Directory.Move(fixture.Install, SetupService.PendingSwapPath(fixture.Install));
        await using var transaction = await fixture.BeginAsync("install");
        await transaction.CommitAsync(default);
        Assert.That(File.Exists(Path.Combine(fixture.Install, InstalledFiles.FileName)), Is.True);
        Assert.That(File.ReadAllText(fixture.History), Is.EqualTo("retained history"));
    }

    private sealed class Installation : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "WinMon.LegacyRecovery-" + Guid.NewGuid().ToString("N"));
        internal string Install => Path.Combine(Root, "Collection");
        internal string History => Path.Combine(Root, "history.bin");
        internal bool Running { get; private set; } = true;
        internal bool Automatic { get; private set; } = true;
        internal bool Stopped { get; private set; }
        internal bool Restored { get; private set; }
        internal bool ServiceExists { get; set; } = true;
        internal bool FailStart { get; set; }
        internal int Stages { get; private set; }
        internal int Stops { get; private set; }
        private readonly NetworkSetupPackage _package;

        internal Installation()
        {
            ProtectedInstallation.CreateDirectory(Root);
            ProtectedInstallation.CreateDirectory(Install);
            File.Copy(typeof(SetupService).Assembly.Location, Path.Combine(Install, SetupPaths.ServiceExecutableName));
            File.WriteAllText(Path.Combine(Install, "unsigned-local-test.txt"),
                "Unsigned developer test; managed by artifacts/local-collection-test/Service.ps1\r\n");
            File.WriteAllText(Path.Combine(Install, "old-extra.txt"), "keep this too");
            AuthorizationPolicy.Save(Path.Combine(Install, SetupPaths.PolicyFileName), [PreviousUser, User]);
            File.WriteAllText(History, "retained history");
            var helper = Path.Combine(Root, "helper");
            File.WriteAllText(helper, "new helper");
            var archive = Path.Combine(Root, "archive.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                zip.CreateEntryFromFile(typeof(SetupService).Assembly.Location, SetupPaths.ServiceExecutableName);
            var manifest = new NetworkSetupManifest(1, typeof(SetupService).Assembly.GetName().Version!.ToString(3),
                "win-x64", 1, new(SetupPaths.SetupExecutableName,
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(helper))), new FileInfo(helper).Length),
                new("collection-service.zip", "", 1));
            // Only the authenticated production entry point opens signed packages. Isolate that boundary here.
            _package = (NetworkSetupPackage)typeof(NetworkSetupPackage)
                .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
                .Invoke([manifest, File.OpenRead(helper), File.OpenRead(archive)]);
        }

        internal async Task InstallAndDisableAsync()
        {
            await using (var install = await BeginAsync("install")) await install.CommitAsync(default);
            await using (var disable = await BeginAsync("disable")) await disable.CommitAsync(default);
        }

        internal Task<SetupTransaction> BeginAsync(string operation, string requester = User) => SetupService.BeginAsync(operation, requester,
            _package, default, new SetupHost
            {
                InstallDirectory = Install,
                PrepareParent = () => ProtectedInstallation.Check(new DirectoryInfo(Root)),
                EnsureOwnedOrAbsent = () => { },
                CaptureState = () => new(ServiceExists, Running, null, Automatic ? 2u : 4u),
                CaptureRegistration = () => null,
                StopOwnedIfRunning = _ => { Stops++; Stopped = true; Running = false; },
                StageCollection = (host, stage, package, existing, sid) =>
                {
                    Stages++;
                    return SetupService.PrepareStaging(host, stage, package, existing, sid);
                },
                StopAndDeleteOwned = _ => Assert.Fail("Recovery must not delete a service."),
                ClearCollectionData = () => Assert.Fail("Repair and disable must not clear history."),
                CreateOrUpdateOwned = _ => { },
                ProvisionCollectionData = _ => () => { },
                GrantCollectionCounterAccess = () => false,
                RevokeCollectionCounterAccess = () => { },
                SetCollectionAutomatic = automatic => Automatic = automatic,
                ProvisionLogs = _ => { },
                VerifyPublisher = _ => { },
                StartAndVerify = _ =>
                {
                    if (FailStart) throw new IOException("start failed");
                    Running = true;
                },
                WriteRegistration = () => { },
                RestoreRegistration = _ => { },
                RestoreService = (state, _) =>
                {
                    Restored = true;
                    Running = state.WasRunning;
                    Automatic = state.StartType == 2;
                }
            });

        public void Dispose()
        {
            _package.Dispose();
            Directory.Delete(Root, true);
        }
    }
}
