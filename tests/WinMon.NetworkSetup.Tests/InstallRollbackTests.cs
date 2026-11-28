using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

[TestFixture]
public sealed class InstallRollbackTests
{
    [Test]
    public void RemovalSelectsPendingSwapWhenOnlyTheOldTreeRemains()
    {
        using var paths = new InstallPaths();
        var pending = SetupService.PendingSwapPath(paths.Current);
        Directory.Move(paths.Backup, pending);
        Assert.That(SetupService.FindRemovalRoot(paths.Current, pending, serviceExists: true), Is.EqualTo(paths.Current));

        Directory.Move(paths.Current, paths.Retired);
        Assert.That(SetupService.FindRemovalRoot(paths.Current, pending, serviceExists: true), Is.EqualTo(pending));
        Assert.That(File.ReadAllText(Path.Combine(pending, "payload")), Is.EqualTo("previous"));
        Assert.That(Directory.Exists(paths.Current), Is.False);

        Directory.Move(pending, paths.Backup);
        Assert.Throws<UnauthorizedAccessException>(() =>
            SetupService.FindRemovalRoot(paths.Current, pending, serviceExists: true));
    }

    [Test]
    public void RollbackRestoresPreviousStateBeforeCleaningTheReplacement()
    {
        using var paths = new InstallPaths();
        var restored = false;
        var cleanupCalled = false;

        SetupService.RollbackInstallFiles(paths.Current, paths.Backup, paths.Retired, true, () =>
        {
            Assert.That(File.ReadAllText(Path.Combine(paths.Current, "payload")), Is.EqualTo("previous"));
            Assert.That(File.ReadAllText(Path.Combine(paths.Retired, "payload")), Is.EqualTo("replacement"));
            restored = true;
        }, retired =>
        {
            cleanupCalled = true;
            Assert.That(restored, Is.True);
            Assert.That(retired, Is.EqualTo(paths.Retired));
            throw new IOException("A replacement file is still open.");
        });

        Assert.That(cleanupCalled, Is.True);
        Assert.That(File.ReadAllText(Path.Combine(paths.Current, "payload")), Is.EqualTo("previous"));
        Assert.That(Directory.Exists(paths.Retired), Is.True);
    }

    [Test]
    public void RollbackMoveFailureReportsAndRetainsTheBackup()
    {
        using var paths = new InstallPaths();
        Directory.CreateDirectory(paths.Retired);

        var error = Assert.Throws<IOException>(() => SetupService.RollbackInstallFiles(paths.Current, paths.Backup,
            paths.Retired, true, () => Assert.Fail("Restored service state before the previous files were in place.")));
        Assert.That(error!.Message, Does.Contain(paths.Backup));
        Assert.That(File.ReadAllText(Path.Combine(paths.Backup, "payload")), Is.EqualTo("previous"));
    }

    private sealed class InstallPaths : IDisposable
    {
        private readonly string _parent = Directory.CreateTempSubdirectory("WinMon-install-rollback-").FullName;

        internal InstallPaths()
        {
            Directory.CreateDirectory(Current);
            Directory.CreateDirectory(Backup);
            File.WriteAllText(Path.Combine(Current, "payload"), "replacement");
            File.WriteAllText(Path.Combine(Backup, "payload"), "previous");
        }

        internal string Current => Path.Combine(_parent, "current");
        internal string Backup => Path.Combine(_parent, "backup");
        internal string Retired => Path.Combine(_parent, "retired");

        public void Dispose() => Directory.Delete(_parent, recursive: true);
    }
}
