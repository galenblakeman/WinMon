using System.Security.AccessControl;
using System.Security.Principal;
using NUnit.Framework;
using WinMon.NetworkSetup;

namespace WinMon.CollectionSetup.Tests;

public sealed class CollectionDataSecurityTests
{
    private const string Service = "S-1-5-80-101-102-103-104-105";
    private const string Reader = "S-1-5-21-1-2-3-1001";
    private static readonly SecurityIdentifier ServiceSid = new(Service);

    [TestCase("BA", false)]
    [TestCase("SY", false)]
    [TestCase("BA", true)]
    [TestCase("SY", true)]
    [TestCase(Service, true)]
    public void TrustedOwnersCanUseServiceWritesAndExplicitReaderAccess(string owner, bool file)
    {
        var security = Descriptor(owner, $"(A;;FA;;;BA)(A;;FA;;;SY)(A;;0x1301bf;;;{Service})(A;;FR;;;{Reader})(A;;RC;;;OW)", file);
        Assert.That(() => CollectionData.ValidateSecurity(security, ServiceSid, file), Throws.Nothing);
    }

    [TestCase(Service, false)]
    [TestCase(Reader, false)]
    [TestCase(Reader, true)]
    public void RejectsUntrustedOwnersBeforeExaminingTheAcl(string owner, bool file)
    {
        var security = Descriptor(owner, $"(A;;FA;;;{Reader})", file);
        Assert.That(() => CollectionData.ValidateSecurity(security, ServiceSid, file),
            Throws.TypeOf<UnauthorizedAccessException>().With.Message.EqualTo("Untrusted collection data owner."));
    }

    [TestCase("FW", "")]
    [TestCase("SD", "")]
    [TestCase("WD", "")]
    [TestCase("WO", "")]
    [TestCase("0x40", "")]
    [TestCase("FW", "ID")]
    [TestCase("FW", "OICIIO")]
    public void RejectsUntrustedWriteDeleteAndAclChangesIncludingInheritedGrants(string rights, string flags)
    {
        var security = Descriptor("BA", $"(A;{flags};{rights};;;{Reader})", false);
        Assert.That(() => CollectionData.ValidateSecurity(security, ServiceSid, false),
            Throws.TypeOf<UnauthorizedAccessException>().With.Message.EqualTo("Untrusted collection data writer."));
    }

    [Test]
    public void AWriteDenyAndAReadGrantDoNotMakeAReaderAnUntrustedWriter()
    {
        var security = Descriptor("SY", $"(D;;FW;;;{Reader})(A;;FR;;;{Reader})", true);
        Assert.That(() => CollectionData.ValidateSecurity(security, ServiceSid, true), Throws.Nothing);
    }

    [Test]
    public void ProvisionedReadersCannotWriteAndServiceGrantsAreInherited()
    {
        var security = CollectionData.CreateAccess(ServiceSid, [Reader]);
        CollectionData.ValidateSecurity(security, ServiceSid, file: false);
        var rules = security.GetAccessRules(true, false, typeof(SecurityIdentifier)).OfType<FileSystemAccessRule>().ToArray();
        var service = rules.Single(rule => rule.IdentityReference == ServiceSid);
        var reader = rules.Single(rule => rule.IdentityReference == new SecurityIdentifier(Reader));
        Assert.Multiple(() =>
        {
            Assert.That(service.FileSystemRights.HasFlag(FileSystemRights.Modify), Is.True);
            Assert.That(service.InheritanceFlags, Is.EqualTo(InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit));
            Assert.That(reader.FileSystemRights.HasFlag(FileSystemRights.ReadAndExecute), Is.True);
            Assert.That(reader.FileSystemRights.HasFlag(FileSystemRights.WriteData), Is.False);
            Assert.That(security.AreAccessRulesProtected, Is.True);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ProvisioningValidatesTheDirectoryAndReturnsTheMatchingRollbackAction(bool exists)
    {
        var events = new List<string>();
        var rollback = CollectionData.ProvisionAccess(exists, () => events.Add("validate"), () => events.Add("create"),
            () =>
            {
                events.Add("replace");
                return () => events.Add("restore");
            }, () => events.Add("reset"));
        rollback();
        Assert.That(events, Is.EqualTo(exists
            ? new[] { "validate", "replace", "restore" } : new[] { "create", "validate", "reset" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    [Category("Integration")]
    public void DirectoryValidationReadsArchiveFileAccessAndRejectsUnexpectedSubdirectories(bool subdirectory)
    {
        var root = Directory.CreateTempSubdirectory("WinMon.CollectionAcl-");
        var archive = Path.Combine(root.FullName, "archive");
        try
        {
            if (subdirectory) Directory.CreateDirectory(archive);
            else File.WriteAllText(archive, "");
            var inspected = new List<string>();
            void Validate() => CollectionData.ValidateDirectory(root, ServiceSid, item =>
            {
                inspected.Add(item.FullName);
                var file = item is FileInfo;
                return Descriptor(file ? Service : "BA", $"(A;;FW;;;{Service})", file);
            });

            if (subdirectory)
                Assert.That(Validate, Throws.TypeOf<UnauthorizedAccessException>()
                    .With.Message.EqualTo("Unexpected collection data directory."));
            else Validate();
            Assert.That(inspected, Is.EqualTo(subdirectory
                ? new[] { root.FullName } : new[] { root.FullName, archive }));
        }
        finally
        {
            if (Directory.Exists(archive)) Directory.Delete(archive);
            else File.Delete(archive);
            root.Delete();
        }
    }

    private static FileSystemSecurity Descriptor(string owner, string rules, bool file)
    {
        FileSystemSecurity security = file ? new FileSecurity() : new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm($"O:{owner}D:P{rules}");
        return security;
    }

    [Test]
    [Category("Integration")]
    public void DirectoryValidationRefreshesMetadataCachedBeforeAclBasedCreation()
    {
        var parent = Directory.CreateTempSubdirectory("WinMon.CollectionFreshAcl-");
        var directory = new DirectoryInfo(Path.Combine(parent.FullName, "collection"));
        try
        {
            Assert.That(directory.Exists, Is.False);
            using var identity = WindowsIdentity.GetCurrent();
            var access = new DirectorySecurity();
            access.SetOwner(identity.User!);
            access.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
            directory.Create(access);
            Assert.That(Directory.Exists(directory.FullName), Is.True);
            Assert.That(() => CollectionData.ValidateDirectory(directory, ServiceSid,
                _ => Descriptor("BA", $"(A;;FA;;;BA)(A;;FW;;;{Service})", false)), Throws.Nothing);
        }
        finally { parent.Delete(true); }
    }
}
