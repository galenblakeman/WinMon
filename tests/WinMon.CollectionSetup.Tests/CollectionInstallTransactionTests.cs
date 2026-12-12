using NUnit.Framework;
using WinMon.NetworkSetup;

namespace WinMon.CollectionSetup.Tests;

public sealed class CollectionInstallTransactionTests
{
    private const string User = "S-1-5-21-1-2-3-1001";

    [TestCase(true)]
    [TestCase(false)]
    public async Task InitialInstallRetainsTheNewTreeOnlyAfterAcknowledgment(bool commit)
    {
        using var fixture = new Installation();
        await using (var transaction = await fixture.BeginAsync())
        {
            Assert.That(Directory.Exists(fixture.DirectoryPath), Is.True);
            Assert.That(fixture.Calls, Is.EqualTo(new[]
                { "stage", "stop", "register", "data", "automatic:True", "logs", "start", "registration" }));
            if (commit) await transaction.CommitAsync(CancellationToken.None);
        }
        Assert.That(Directory.Exists(fixture.DirectoryPath), Is.EqualTo(commit));
        Assert.That(fixture.Calls.Skip(8), Is.EqualTo(commit ? new[] { "release" } :
            new[] { "stop", "restore-data", "restore-service", "restore-registration", "release" }));
    }

    [Test]
    public void FailedActivationRestoresPreviouslyProvisionedDataAndService()
    {
        using var fixture = new Installation { StartError = new IOException("startup failed") };
        var error = Assert.ThrowsAsync<SetupFailure>(async () => await fixture.BeginAsync());
        Assert.Multiple(() =>
        {
            Assert.That(error!.Phase, Is.EqualTo("service"));
            Assert.That(error.InnerException, Is.SameAs(fixture.StartError));
            Assert.That(Directory.Exists(fixture.DirectoryPath), Is.False);
            Assert.That(fixture.Calls, Does.Contain("restore-data"));
            Assert.That(fixture.Calls, Does.Contain("restore-service"));
            Assert.That(fixture.Calls, Does.Not.Contain("registration"));
        });
    }

    private sealed class Installation : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("WinMon.CollectionInstall-");
        internal string DirectoryPath => Path.Combine(_root.FullName, "Collection");
        internal List<string> Calls { get; } = [];
        internal IOException? StartError { get; init; }

        internal Task<SetupTransaction> BeginAsync() => SetupService.BeginAsync("install", User, null!,
            CancellationToken.None, new SetupHost
            {
                InstallDirectory = DirectoryPath,
                PrepareParent = () => { },
                AcquireLock = (_, _) => Task.FromResult<IDisposable>(new Lease(Calls)),
                EnsureOwnedOrAbsent = () => { },
                CaptureState = () => new(false, false, null),
                CaptureRegistration = () => null,
                StageCollection = (_, stage, _, existing, sid) =>
                {
                    Assert.That(existing, Is.False);
                    Assert.That(sid, Is.EqualTo(User));
                    Directory.CreateDirectory(stage);
                    Calls.Add("stage");
                    return [sid];
                },
                StopOwnedIfRunning = _ => Calls.Add("stop"),
                CreateOrUpdateOwned = users =>
                {
                    Assert.That(users, Is.EqualTo(new[] { User }));
                    Calls.Add("register");
                },
                ProvisionCollectionData = _ =>
                {
                    Calls.Add("data");
                    return () => Calls.Add("restore-data");
                },
                SetCollectionAutomatic = enabled => Calls.Add($"automatic:{enabled}"),
                ProvisionLogs = _ => Calls.Add("logs"),
                StartAndVerify = _ =>
                {
                    Calls.Add("start");
                    if (StartError is not null) throw StartError;
                },
                WriteRegistration = () => Calls.Add("registration"),
                RestoreRegistration = _ => Calls.Add("restore-registration"),
                RestoreService = (_, _) => Calls.Add("restore-service")
            });

        public void Dispose()
        {
            foreach (var directory in _root.EnumerateDirectories()) directory.Delete();
            _root.Delete();
        }

        private sealed class Lease(List<string> calls) : IDisposable
        {
            public void Dispose() => calls.Add("release");
        }
    }
}
