using System.IO.Pipes;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class NetworkServiceClientTests
{
    [Test]
    [NUnit.Framework.Category("Integration")]
    public async Task NetworkServiceClientImplementsTrafficSubscriptionDirectly()
    {
        var name = $"winmon-test-{Guid.NewGuid():N}";
        using var tokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = tokenSource.Token;
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await using INetworkTrafficConnection connection = new NetworkServiceClient(pipe);
        await Task.WhenAll(server.WaitForConnectionAsync(token), pipe.ConnectAsync(token));

        var subscription = connection.SubscribeAsync(token);
        await Respond("subscribe");
        await subscription;
        var expected = Valid();
        var snapshot = connection.SnapshotAsync(token);
        await Respond("snapshot", expected);
        Assert.That((await snapshot).SubscriptionId, Is.EqualTo(expected.SubscriptionId));

        var disposal = connection.DisposeAsync().AsTask();
        await Respond("unsubscribe");
        await disposal;
        Assert.That(pipe.IsConnected, Is.False);

        async Task Respond(string operation, ProcessNetworkSnapshot? value = null)
        {
            var request = await NetworkServiceProtocol.ReadAsync<NetworkServiceRequest>(server, token);
            Assert.That(request.Operation, Is.EqualTo(operation));
            await NetworkServiceProtocol.WriteAsync(server, new NetworkServiceResponse(NetworkServiceProtocol.Version,
                "ok", value), token);
        }
    }

    [Test]
    public void Configuration_RequiresOwnProcessSystemAccountAndExactProtectedCommand()
    {
        var expected = $"\"{ProtectedServiceEndpoints.Network.InstalledServiceExecutable}\"";
        Assert.That(Matches(0x10, "LocalSystem", expected), Is.True);
        Assert.That(Matches(0x20, "LocalSystem", expected), Is.False);
        Assert.That(Matches(0x10, "OtherUser", expected), Is.False);
        Assert.That(Matches(0x10, "LocalSystem", expected + " --command"), Is.False);
        Assert.That(Matches(0x10, "LocalSystem", "\"C:\\Users\\Public\\service.exe\""), Is.False);

        static bool Matches(uint type, string account, string command)
        {
            return ProtectedServiceIdentity.ConfigurationMatches(ProtectedServiceEndpoints.Network, type, account,
                command);
        }
    }

    private static ProcessNetworkSnapshot Valid()
    {
        return new ProcessNetworkSnapshot(Guid.NewGuid(), 1, 100, 10, 20, 70,
                ProcessNetworkQuality.Provisional, 0, 0, [new ProcessNetworkReading(42, 100, 500, 1000, 100, 200)])
            { SubscriptionId = Guid.NewGuid() };
    }

    [Test]
    public void ValidateResponse_RejectsProtocolMismatchSeparatelyFromServiceRejection()
    {
        var mismatch = Assert.Throws<NetworkServiceProtocolMismatchException>(() =>
            NetworkServiceClient.ValidateResponse(new NetworkServiceResponse(NetworkServiceProtocol.Version + 1,
                "ok")));
        Assert.Multiple(() =>
        {
            Assert.That(mismatch!.ActualVersion, Is.EqualTo(NetworkServiceProtocol.Version + 1));
            Assert.That(mismatch.ExpectedVersion, Is.EqualTo(NetworkServiceProtocol.Version));
            Assert.That(
                () => NetworkServiceClient.ValidateResponse(new NetworkServiceResponse(NetworkServiceProtocol.Version,
                    "rejected")),
                Throws.TypeOf<InvalidOperationException>().And.Not.TypeOf<NetworkServiceProtocolMismatchException>());
        });
    }
}