using System.Security.AccessControl;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

[TestFixture]
public sealed class NativeServiceTests
{
    [TestCase(1u, false)]
    [TestCase(4u, true)]
    public void StableStateCanBeCapturedForRollback(uint state, bool running)
    {
        Assert.That(NativeService.WasRunning(state), Is.EqualTo(running));
    }

    [TestCase(0u)]
    [TestCase(2u)]
    [TestCase(3u)]
    [TestCase(5u)]
    [TestCase(6u)]
    [TestCase(7u)]
    [TestCase(8u)]
    public void OtherStatesCannotBeCapturedForRollback(uint state)
    {
        Assert.Throws<InvalidOperationException>(() => NativeService.WasRunning(state));
    }

    [TestCase(1u)]
    [TestCase(4u)]
    [TestCase(5u)]
    [TestCase(6u)]
    [TestCase(7u)]
    public void StoppedRunningAndPausedStatesCanProceedPastStopPreparation(uint state)
    {
        Assert.DoesNotThrow(() => NativeService.ValidateStoppableState(state));
    }

    [TestCase(0u)]
    [TestCase(2u)]
    [TestCase(3u)]
    [TestCase(8u)]
    public void StopPreparationRejectsOtherStatesAfterPolling(uint state)
    {
        Assert.Throws<InvalidOperationException>(() => NativeService.ValidateStoppableState(state));
    }

    [Test]
    public void Descriptor_GrantsOnlyReadStartAndQueryToProvisionedUser()
    {
        const string user = "S-1-5-21-1-2-3-1001";
        var descriptor = new RawSecurityDescriptor(NativeService.Descriptor([user]), 0);
        Assert.That(descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected), Is.True);
        var rules = descriptor.DiscretionaryAcl!.Cast<CommonAce>().ToArray();
        Assert.That(rules, Has.Length.EqualTo(4));
        Assert.That(rules.Single(rule => rule.SecurityIdentifier.Value == user).AccessMask, Is.EqualTo(0x15));
        Assert.That(rules.Single(rule => rule.SecurityIdentifier.Value == BackgroundCollection.ServiceSid).AccessMask,
            Is.EqualTo(0x15), "Background collection opens and starts the service like a provisioned user.");
        Assert.That(rules.Where(rule => rule.AccessMask != 0x15).Select(rule => rule.SecurityIdentifier.Value),
            Is.EquivalentTo(new[] { "S-1-5-18", "S-1-5-32-544" }));
    }

    [TestCase("O:BAD:P(A;;0xF01FF;;;SY)(A;;0x15;;;S-1-5-21-1-2-3-1001)", true)]
    [TestCase("O:SYD:P(A;;0xF01FF;;;BA)(A;;0x15;;;S-1-5-21-1-2-3-1001)", true)]
    [TestCase("O:BAD:P(A;;0xF01FF;;;BU)", false)]
    [TestCase("O:BUD:P(A;;0xF01FF;;;SY)", false)]
    [TestCase("D:P(A;;0xF01FF;;;SY)", false)]
    [TestCase("O:BA", false)]
    public void ValidateSecurity_RequiresTrustedOwnerAndLimitedUntrustedRights(string sddl, bool allowed)
    {
        var descriptor = new RawSecurityDescriptor(sddl);
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        if (allowed) Assert.DoesNotThrow(() => NativeService.ValidateSecurity(bytes));
        else Assert.Throws<UnauthorizedAccessException>(() => NativeService.ValidateSecurity(bytes));
    }

    [Test]
    public void Descriptor_RejectsMissingOrExcessiveProvisioning()
    {
        Assert.Throws<InvalidDataException>(() => NativeService.Descriptor([]));
        Assert.Throws<InvalidDataException>(() => NativeService.Descriptor(
            Enumerable.Repeat("S-1-5-21-1-2-3-1001", AuthorizationPolicy.MaximumUsers + 1).ToArray()));
    }

    [Test]
    public void ConfigurationMatches_AcceptsOnlyExactFixedIdentity()
    {
        Assert.That(NativeService.ConfigurationMatches(0x10, 3, "LocalSystem", $"\"{SetupPaths.ServiceExecutable}\""),
            Is.True);
    }

    [TestCase(0x20u, 3u, "LocalSystem", "")]
    [TestCase(0x10u, 2u, "LocalSystem", "")]
    [TestCase(0x10u, 3u, "NetworkService", "")]
    public void ConfigurationMatches_RejectsDifferentServiceIdentity(uint serviceType, uint startType, string account,
        string ignored)
    {
        Assert.That(
            NativeService.ConfigurationMatches(serviceType, startType, account, $"\"{SetupPaths.ServiceExecutable}\""),
            Is.False);
    }

    [Test]
    public void ConfigurationMatches_RejectsArgumentsAndDifferentPath()
    {
        Assert.That(
            NativeService.ConfigurationMatches(0x10, 3, "LocalSystem", $"\"{SetupPaths.ServiceExecutable}\" --debug"),
            Is.False);
        Assert.That(NativeService.ConfigurationMatches(0x10, 3, "LocalSystem", "\"C:\\Users\\Public\\service.exe\""),
            Is.False);
    }
}