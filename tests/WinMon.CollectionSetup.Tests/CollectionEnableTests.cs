using System.IO.Compression;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.NetworkSetup;
using WinMon.NetworkSetup.Tests;

namespace WinMon.CollectionSetup.Tests;

[Category("Integration")]
[Category("Elevated")]
[Explicit("Uses isolated administrator-owned installation trees; never touches installed services or history.")]
public sealed class CollectionEnableTests
{
    private const string User = "S-1-5-21-1-2-3-1001";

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

    private sealed class Installation : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "WinMon.CollectionEnable-" + Guid.NewGuid().ToString("N"));
        internal string Install => Path.Combine(Root, "Collection");
        internal string History => Path.Combine(Root, "history.bin");
        internal bool Running { get; private set; }
        internal bool Automatic { get; private set; }
        internal bool ServiceExists { get; private set; }
        internal bool FailStart { get; set; }
        internal int Stages { get; private set; }
        internal int Stops { get; private set; }
        private readonly NetworkSetupPackage _package;

        internal Installation()
        {
            ProtectedInstallation.CreateDirectory(Root);
            File.WriteAllText(History, "retained history");
            var helper = Path.Combine(Root, "helper");
            File.WriteAllText(helper, "new helper");
            var archive = Path.Combine(Root, "archive.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                zip.CreateEntryFromFile(typeof(SetupService).Assembly.Location, SetupPaths.ServiceExecutableName);
            _package = SetupTestHost.OwnedPackage(helper, archive);
        }

        internal async Task InstallAndDisableAsync()
        {
            await using (var install = await BeginAsync("install")) await install.CommitAsync(default);
            await using (var disable = await BeginAsync("disable")) await disable.CommitAsync(default);
        }

        internal Task<SetupTransaction> BeginAsync(string operation, string requester = User) => SetupService.BeginAsync(operation, requester,
            _package, default, SetupTestHost.Guarded with
            {
                InstallDirectory = Install,
                PrepareParent = () => ProtectedInstallation.Check(new DirectoryInfo(Root)),
                AcquireLock = SetupService.AcquireLockAsync,
                EnsureOwnedOrAbsent = () => { },
                ReadCollectionUsers = SetupService.ReadCollectionUsers,
                CaptureState = () => new(ServiceExists, Running, null, Automatic ? 2u : 4u),
                CaptureRegistration = () => null,
                StopOwnedIfRunning = _ => { Stops++; Running = false; },
                StageCollection = (host, stage, package, existing, sid) =>
                {
                    Stages++;
                    return SetupService.PrepareStaging(host, stage, package, existing, sid);
                },
                CreateOrUpdateOwned = _ => ServiceExists = true,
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
                    ServiceExists = state.Exists;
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
