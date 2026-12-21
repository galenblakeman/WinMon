using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class ProtectedServicePolicyTests
{
    private const string Account = "S-1-5-21-1-2-3-1001";

    [Test]
    public void LoadAllowedUsers_RejectsNullAndAnUninstalledExecutable()
    {
        Assert.That(
            Assert.Throws<ArgumentNullException>(() => ProtectedServicePolicy.LoadAllowedUsers(null!))!.ParamName,
            Is.EqualTo("endpoint"));
        var endpoint = ProtectedServiceEndpoints.Sensor with
        {
            InstallDirectoryName = "test-" + Guid.NewGuid().ToString("N")
        };
        Assert.That(
            Assert.Throws<UnauthorizedAccessException>(() => ProtectedServicePolicy.LoadAllowedUsers(endpoint))!
                .Message,
            Is.EqualTo("Privileged service must run from its protected installation directory."));
    }

    [Test]
    public void WithCollector_AddsTheCollectorOnlyToSensorAndNetworkServices()
    {
        IReadOnlyCollection<string> users = [Account];
        Assert.That(ProtectedServicePolicy.WithCollector(ProtectedServiceEndpoints.Sensor, users),
            Is.EquivalentTo(new[] { Account, BackgroundCollection.ServiceSid }));
        Assert.That(ProtectedServicePolicy.WithCollector(ProtectedServiceEndpoints.Network, users),
            Is.EquivalentTo(new[] { Account, BackgroundCollection.ServiceSid }));
        Assert.That(ProtectedServicePolicy.WithCollector(ProtectedServiceEndpoints.Collection, users),
            Is.EqualTo(new[] { Account }));
    }

    [Test]
    public void ValidateUsers_RequiresExplicitCanonicalSidsAndDeduplicates()
    {
        Assert.That(ProtectedServicePolicy.ValidateUsers([Account, Account]), Is.EqualTo(new[] { Account }));
        Assert.Throws<ArgumentNullException>(() => ProtectedServicePolicy.ValidateUsers(null!));
        Assert.Throws<InvalidDataException>(() => ProtectedServicePolicy.ValidateUsers([]));
        Assert.Throws<InvalidDataException>(() => ProtectedServicePolicy.ValidateUsers(Enumerable.Repeat(Account, 65)));
        Assert.Throws<InvalidDataException>(() => ProtectedServicePolicy.ValidateUsers([""]));
        Assert.Throws<InvalidDataException>(() => ProtectedServicePolicy.ValidateUsers([new string('x', 185)]));
        Assert.Throws<InvalidDataException>(() => ProtectedServicePolicy.ValidateUsers(["S-1-1-0"]));
        Assert.Throws<InvalidDataException>(() => ProtectedServicePolicy.ValidateUsers(["S-1-5-7"]));
        Assert.Throws<InvalidDataException>(() => ProtectedServicePolicy.ValidateUsers(["S-1-5-11"]));
        Assert.That(() => ProtectedServicePolicy.ValidateUsers(["not-a-sid"]), Throws.Exception);
    }

    [TestCase(0, false)]
    [TestCase(1, true)]
    [TestCase(64, true)]
    [TestCase(65, false)]
    public void RawUserCountIsBoundedBeforeDuplicateRemoval(int count, bool accepted)
    {
        var users = Enumerable.Repeat(Account, count).ToArray();
        if (accepted) Assert.That(ProtectedServicePolicy.ValidateUsers(users), Is.EqualTo(new[] { Account }));
        else
            Assert.That(
                Assert.Throws<InvalidDataException>(() => ProtectedServicePolicy.ValidateUsers(users))!.Message,
                Is.EqualTo("Invalid number of provisioned users."));
    }

    [Test]
    public void SixtyFourDifferentAccountsAreRetainedWithoutChangingTheirIdentifiers()
    {
        var users = Enumerable.Range(1001, 64).Select(id => "S-1-5-21-1-2-3-" + id).ToArray();
        Assert.That(ProtectedServicePolicy.ValidateUsers(users), Is.EquivalentTo(users));
    }

    [TestCase("S-1-1-0")]
    [TestCase("S-1-5-7")]
    [TestCase("S-1-5-11")]
    public void BroadPrincipalsAreRejectedWithTheExplicitAccountError(string sid)
    {
        Assert.That(Assert.Throws<InvalidDataException>(() => ProtectedServicePolicy.ValidateUsers([sid]))!.Message,
            Is.EqualTo("Authorization requires explicit account SIDs."));
    }

    [TestCase("null")]
    [TestCase("empty")]
    [TestCase("overlong")]
    public void MissingOrOverlongUserIdentifiersKeepTheirValidationError(string kind)
    {
        var sid = kind == "null" ? null : kind == "empty" ? "" : new string('x', 185);
        Assert.That(Assert.Throws<InvalidDataException>(() => ProtectedServicePolicy.ValidateUsers([sid!]))!.Message,
            Is.EqualTo("Invalid provisioned SID."));
    }

    [TestCase(false)]
    [TestCase(true)]
    [Category("Integration")]
    public void NativeProtectionRejectsAnUntrustedTemporaryInstallationEntry(bool directory)
    {
        using var tree = new PolicyDirectory();
        FileSystemInfo item;
        if (directory)
        {
            item = tree.Root;
            var security = tree.Root.GetAccessControl();
            security.AddAccessRule(WorldWrite());
            tree.Root.SetAccessControl(security);
        }
        else
        {
            var file = new FileInfo(Path.Combine(tree.Root.FullName, "empty-test-file"));
            File.WriteAllText(file.FullName, "");
            var security = file.GetAccessControl();
            security.AddAccessRule(WorldWrite());
            file.SetAccessControl(security);
            item = file;
        }

        var error = Assert.Throws<UnauthorizedAccessException>(() => ProtectedServicePolicy.ValidateInstalledItem(item));
        Assert.That(error!.Message, Is.AnyOf("Service installation has an untrusted owner.",
            "Service installation is writable by an untrusted account."));
        return;

        static FileSystemAccessRule WorldWrite()
        {
            return new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                FileSystemRights.Write, AccessControlType.Allow);
        }
    }

    [Test]
    [Category("Integration")]
    public void ReadInstallation_ValidatesAncestorsAndEntriesBeforeReadingUsers()
    {
        var path = Path.Combine(Path.GetTempPath(), "WinMon-policy-test-" + Guid.NewGuid().ToString("N"));
        var root = Directory.CreateDirectory(path);
        try
        {
            var child = root.CreateSubdirectory("child");
            var payload = Path.Combine(child.FullName, "payload.txt");
            File.WriteAllText(payload, "payload");
            var policy = Path.Combine(root.FullName, "allowed-users.json");
            File.WriteAllText(policy, JsonSerializer.Serialize(new[] { Account }));
            var checkedItems = new List<string>();
            var users = ProtectedServicePolicy.ReadInstallation(root, root.FullName,
                item => checkedItems.Add(item.FullName));
            Assert.That(users, Is.EqualTo(new[] { Account }));
            Assert.That(checkedItems[0], Is.EqualTo(root.FullName));
            Assert.That(checkedItems.Skip(1), Is.EquivalentTo(new[] { child.FullName, payload, policy }));
            Assert.That(checkedItems.IndexOf(child.FullName), Is.LessThan(checkedItems.IndexOf(payload)));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Test]
    [Category("Integration")]
    public void ReadInstallation_RejectsInvalidPolicyAndPropagatesProtectionFailure()
    {
        var path = Path.Combine(Path.GetTempPath(), "WinMon-policy-test-" + Guid.NewGuid().ToString("N"));
        var root = Directory.CreateDirectory(path);
        try
        {
            var policy = Path.Combine(root.FullName, "allowed-users.json");
            File.WriteAllText(policy, "");
            Assert.Throws<InvalidDataException>(() =>
                ProtectedServicePolicy.ReadInstallation(root, root.FullName, _ => { }));
            File.WriteAllText(policy, "null");
            Assert.Throws<InvalidDataException>(() =>
                ProtectedServicePolicy.ReadInstallation(root, root.FullName, _ => { }));
            var denied = new UnauthorizedAccessException("denied");
            Assert.That(Assert.Throws<UnauthorizedAccessException>(() =>
                ProtectedServicePolicy.ReadInstallation(root, root.FullName, _ => throw denied)), Is.SameAs(denied));
        }
        finally
        {
            root.Delete(true);
        }
    }
}
