using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

[TestFixture]
public sealed class InstallationRecoveryTests
{
    [TestCase(0)]
    [TestCase(65_537)]
    public void InventoryReaderRejectsOutOfRangeSize(int length)
    {
        using var stream = new MemoryStream(new byte[length]);
        Assert.That(Assert.Throws<InvalidDataException>(() => InstalledFiles.ReadList(stream))!.Message,
            Is.EqualTo("Invalid installed file list."));
        Assert.That(stream.Position, Is.Zero);
    }

    [Test]
    public void InventoryReaderRejectsNullAndPreservesTheDeclaredInventory()
    {
        using var emptyManifest = new MemoryStream("null"u8.ToArray());
        Assert.That(Assert.Throws<InvalidDataException>(() => InstalledFiles.ReadList(emptyManifest))!.Message,
            Is.EqualTo("Missing installed file list."));
        using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(Manifest,
            InstallationJsonContext.Default.InstalledFileList));
        var actual = InstalledFiles.ReadList(stream);
        Assert.That(actual.Owner, Is.EqualTo(Manifest.Owner));
        Assert.That(actual.Files, Is.EqualTo(Manifest.Files));
    }

    [Test]
    [Category("Integration")]
    [Category("Elevated")]
    [Explicit("Requires elevation to assign protected owners and permissions.")]
    public void ProtectedInventory_RoundTripsNestedFilesAndRejectsMissingPayload()
    {
        var root = Path.Combine(Path.GetTempPath(), $"WinMon-inventory-{Guid.NewGuid():N}");
        try
        {
            ProtectedInstallation.CreateDirectory(root);
            ProtectedInstallation.CreateDirectory(Path.Combine(root, "runtime"));
            foreach (var file in Manifest.Files)
                using (var stream = ProtectedInstallation.CreateFile(Path.Combine(root, file), FileMode.CreateNew,
                           FileAccess.Write, FileShare.None))
                {
                    stream.Write([1, 2, 3]);
                }

            SetupService.ProtectTree(root);
            InstalledFiles.Write(root);
            var tree = InstalledFiles.Validate(root);
            Assert.That(tree.OfType<FileInfo>().Select(file => Path.GetRelativePath(root, file.FullName)),
                Is.EquivalentTo(Manifest.Files.Append(InstalledFiles.FileName)));
            Assert.That(tree.OfType<DirectoryInfo>().Count(), Is.EqualTo(2));
            foreach (var item in tree) Assert.DoesNotThrow(() => ProtectedInstallation.Check(item));
            File.Delete(Path.Combine(root, SetupPaths.ServiceExecutableName));
            Assert.Throws<InvalidDataException>(() => InstalledFiles.Validate(root));
            _ = InstalledFiles.Validate(root, true, out var complete);
            Assert.That(complete, Is.False);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static InstalledFileList Manifest => new(SetupPaths.ServiceName + ".v1",
    [
        SetupPaths.ServiceExecutableName, SetupPaths.SetupExecutableName, SetupPaths.PolicyFileName,
        @"runtime\native.dll"
    ]);

    [Test]
    public void RecoveryAcceptsOnlyMissingExpectedFilesAndReportsIncomplete()
    {
        string[] remaining = [InstalledFiles.FileName, SetupPaths.PolicyFileName];
        Assert.That(InstalledFiles.ValidateContents(Manifest, remaining, [".", "runtime"], true), Is.False);
        Assert.That(() => InstalledFiles.ValidateContents(Manifest, remaining, ["."], false),
            Throws.TypeOf<InvalidDataException>());
        Assert.That(InstalledFiles.ValidateContents(Manifest,
            Manifest.Files.Append(InstalledFiles.FileName), [".", "runtime"], true), Is.True);
    }

    [Test]
    public void RecoveryRejectsUnexpectedFilesDirectoriesAndMissingInventory()
    {
        string[] remaining = [InstalledFiles.FileName, SetupPaths.PolicyFileName];
        Assert.That(() => InstalledFiles.ValidateContents(Manifest, remaining.Append("unrelated.txt"), ["."], true),
            Throws.TypeOf<InvalidDataException>());
        Assert.That(() => InstalledFiles.ValidateContents(Manifest, remaining, [".", "unrelated"], true),
            Throws.TypeOf<InvalidDataException>());
        Assert.That(() => InstalledFiles.ValidateContents(Manifest, [SetupPaths.PolicyFileName], ["."], true),
            Throws.TypeOf<InvalidDataException>());
        Assert.That(() => InstalledFiles.ValidateContents(Manifest with { Owner = "other" }, remaining, ["."], true),
            Throws.TypeOf<InvalidDataException>());
        Assert.That(
            () => InstalledFiles.ValidateContents(Manifest with { Files = ["../outside"] }, remaining, ["."], true),
            Throws.TypeOf<InvalidDataException>());
    }

    [TestCase(false)]
    [TestCase(true)]
    [Category("Integration")]
    public void RemovalVacatesCanonicalPathBeforeCleanupEvenWhenInterrupted(bool interrupted)
    {
        var parent = Path.Combine(Path.GetTempPath(), $"WinMon-network-setup-{Guid.NewGuid():N}");
        var root = Path.Combine(parent, "NetworkMonitor");
        var retired = Path.Combine(parent, "retired");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "payload"), "original");
        try
        {
            SetupService.RetireInstallation(root, retired, path =>
            {
                Assert.That(Directory.Exists(root), Is.False);
                Assert.That(File.ReadAllText(Path.Combine(path, "payload")), Is.EqualTo("original"));
                if (interrupted) throw new IOException("locked file");
                Directory.Delete(path, true);
            });
            Assert.That(Directory.Exists(root), Is.False);
            Assert.That(Directory.Exists(retired), Is.EqualTo(interrupted));
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "replacement"), "healthy");
            Assert.That(File.ReadAllText(Path.Combine(root, "replacement")), Is.EqualTo("healthy"));
        }
        finally
        {
            Directory.Delete(parent, true);
        }
    }

    [Test]
    [Category("Integration")]
    public void FailedQuarantinePreservesInstallationAndDoesNotRunCleanup()
    {
        var parent = Path.Combine(Path.GetTempPath(), $"WinMon-network-setup-{Guid.NewGuid():N}");
        var root = Path.Combine(parent, "NetworkMonitor");
        var retired = Path.Combine(parent, "retired");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(retired);
        try
        {
            Assert.That(() => SetupService.RetireInstallation(root, retired, _ => Assert.Fail("Cleanup ran"),
                    () => Assert.Fail("Uninstall entry was removed")),
                Throws.InstanceOf<IOException>());
            Assert.That(Directory.Exists(root), Is.True);
        }
        finally
        {
            Directory.Delete(parent, true);
        }
    }

    [Test]
    [Category("Integration")]
    [Category("Elevated")]
    [Explicit("Requires elevation to assign protected owners and permissions.")]
    public void RecoveryValidatesProtectedTreeBeforeAcceptingMissingFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), $"WinMon-recovery-{Guid.NewGuid():N}");
        try
        {
            ProtectedInstallation.CreateDirectory(root);
            using (var stream = ProtectedInstallation.CreateFile(Path.Combine(root, InstalledFiles.FileName),
                       FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, Manifest, InstallationJsonContext.Default.InstalledFileList);
            }

            InstalledFiles.Validate(root, true, out var complete);
            Assert.That(complete, Is.False);
            Assert.That(() => InstalledFiles.Validate(root), Throws.TypeOf<InvalidDataException>());

            var extra = Path.Combine(root, "unrelated.txt");
            using (ProtectedInstallation.CreateFile(extra, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }

            Assert.That(() => InstalledFiles.Validate(root, true, out _), Throws.TypeOf<InvalidDataException>());
            File.Delete(extra);

            var policy = Path.Combine(root, SetupPaths.PolicyFileName);
            using (ProtectedInstallation.CreateFile(policy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }

            var fileSecurity = ProtectedInstallation.FileSecurity();
            fileSecurity.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.WriteData, AccessControlType.Allow));
            new FileInfo(policy).SetAccessControl(fileSecurity);
            Assert.That(() => InstalledFiles.Validate(root, true, out _), Throws.TypeOf<UnauthorizedAccessException>());
            new FileInfo(policy).SetAccessControl(ProtectedInstallation.FileSecurity());

            var security = ProtectedInstallation.Security();
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.WriteData, AccessControlType.Allow));
            new DirectoryInfo(root).SetAccessControl(security);
            Assert.That(() => InstalledFiles.Validate(root, true, out _), Throws.TypeOf<UnauthorizedAccessException>());
            new DirectoryInfo(root).SetAccessControl(ProtectedInstallation.Security());

            Directory.CreateSymbolicLink(Path.Combine(root, "runtime"), Path.GetTempPath());
            Assert.That(() => InstalledFiles.Validate(root, true, out _), Throws.TypeOf<UnauthorizedAccessException>());
            Directory.Delete(Path.Combine(root, "runtime"));

            File.Delete(Path.Combine(root, InstalledFiles.FileName));
            Assert.That(() => InstalledFiles.Validate(root, true, out _), Throws.TypeOf<FileNotFoundException>());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}