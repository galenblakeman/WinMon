using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

public sealed class CollectionSetupRequestTests
{
    [TestCase("install")]
    [TestCase("enable")]
    [TestCase("disable")]
    [TestCase("clear")]
    [TestCase("remove")]
    [TestCase("remove-and-clear")]
    public void AcceptsOnlyTheSupportedCommandsWhenTheBundleIsAvailable(string operation)
    {
        Assert.That(() => NetworkSetupBroker.ValidateCollectionRequest(operation, true), Throws.Nothing);
    }

    [TestCase("")]
    [TestCase("revoke")]
    [TestCase("CLEAR")]
    public void InvalidOperationsAreRejectedWithoutNormalizingTheWireCommand(string operation)
    {
        Assert.That(() => NetworkSetupBroker.ValidateCollectionRequest(operation, true),
            Throws.ArgumentException.With.Property("ParamName").EqualTo("operation"));
    }

    [Test]
    public void AnUnavailableBundleTakesPrecedenceOverAnInvalidCommand()
    {
        Assert.That(() => NetworkSetupBroker.ValidateCollectionRequest("unknown", false),
            Throws.InvalidOperationException.With.Message.EqualTo("Signed collection setup is unavailable."));
    }

    [Test]
    public void UnsignedAppRejectsCollectionSetupBeforeLaunchingAnything()
    {
        Assert.That(NetworkSetupBroker.CollectionAvailable, Is.False);
        Assert.That(async () => await new NetworkSetupBroker(collection: true).RunAsync("clear",
                _ => throw new AssertionException("Unavailable setup must not launch."), CancellationToken.None),
            Throws.InvalidOperationException.With.Message.EqualTo("Signed collection setup is unavailable."));
    }
}
