using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;
using NetworkSetupWireJsonContext = MonCore.Windows.Monitoring.NetworkSetupWireJsonContext;

namespace WinMon.Tests;

[TestFixture]
public sealed class NetworkSetupBrokerTests
{
    [Test]
    public void InvalidSetupRequestStopsBeforeLaunchingAnyHelper()
    {
        var task = () => NetworkSetupBroker.Network.RunAsync("unsupported", _ =>
            throw new AssertionException("An invalid request reached verification."), CancellationToken.None);
        if (NetworkSetupBroker.IsAvailable)
            Assert.ThrowsAsync<ArgumentException>(async () => await task());
        else
            Assert.ThrowsAsync<InvalidOperationException>(async () => await task());
    }

    [TestCase("network", "install")]
    [TestCase("network", "remove")]
    [TestCase("sensor", "install")]
    [TestCase("collection", "enable")]
    public void CancelledSetupSessionLeavesNoStagingFolderAndNeverVerifies(string service, string operation)
    {
        var broker = service switch
        {
            "network" => NetworkSetupBroker.Network,
            "sensor" => NetworkSetupBroker.Sensor,
            _ => NetworkSetupBroker.Collection
        };
        var pattern = ServiceSetupBatchWire.Describe(service).Item1.SetupPipePrefix + "*";
        var before = Directory.GetDirectories(Path.GetTempPath(), pattern);

        // An already cancelled token stops the session before it can unpack or elevate a helper.
        Assert.That(async () => await broker.RunSetupSessionAsync(operation,
                _ => throw new AssertionException("A cancelled session reached verification."),
                new CancellationToken(true)),
            Throws.InstanceOf<OperationCanceledException>());

        Assert.That(Directory.GetDirectories(Path.GetTempPath(), pattern), Is.EquivalentTo(before));
    }

    [TestCase("service", true)]
    [TestCase("bad-phase", false)]
    public async Task ExpectAsync_AcceptsOnlyWhitelistedFailureMetadata(string failurePhase, bool accepted)
    {
        await using var pipe = new MemoryStream();
        await NetworkSetupWire.WriteAsync(pipe,
            new NetworkSetupReply(NetworkSetupWire.Version, "failed", failurePhase, 5),
            NetworkSetupWireJsonContext.Default.NetworkSetupReply, default);
        pipe.Position = 0;
        if (accepted)
        {
            var error = Assert.ThrowsAsync<NetworkSetupFailedException>(async () =>
                await NetworkSetupBroker.Network.ExpectAsync(pipe, "ready", default));
            Assert.That(error!.Phase, Is.EqualTo("service"));
            Assert.That(error.ErrorCode, Is.EqualTo(5));
            Assert.That(error.Message, Does.Contain("service").And.Contain("5"));
        }
        else
        {
            Assert.ThrowsAsync<InvalidDataException>(async () =>
                await NetworkSetupBroker.Network.ExpectAsync(pipe, "ready", default));
        }
    }

    [Test]
    public async Task HelperFailureDetailsReachTheCallerWithoutReplacingTheNativeCode()
    {
        await using var pipe = new MemoryStream();
        await NetworkSetupWire.WriteAsync(pipe,
            new NetworkSetupReply(1, "failed", "prepare", unchecked((int)0x80070002),
                "Could not find installed-files.json."), NetworkSetupWireJsonContext.Default.NetworkSetupReply, default);
        pipe.Position = 0;
        var error = Assert.ThrowsAsync<NetworkSetupFailedException>(() =>
            NetworkSetupBroker.Network.ExpectAsync(pipe, "ready", default))!;
        Assert.That(error.Detail, Is.EqualTo("Could not find installed-files.json."));
        Assert.That(error.ErrorCode, Is.EqualTo(unchecked((int)0x80070002)));
    }
}
