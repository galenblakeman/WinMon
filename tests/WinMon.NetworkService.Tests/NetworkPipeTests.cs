using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.NetworkService.Tests;

[TestFixture]
public sealed partial class NetworkPipeTests
{
    [Test]
    [Category("Integration")]
    public async Task AllProcessesSubscription_RequiresTheConnectedAdministratorToken()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var isAdministrator = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        using var stop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var clock = new CollectorTestClock();
        var pipeName = $"WinMon-NetworkPipeTest-{Guid.NewGuid():N}";
        var scopes = new List<bool>();
        var server = new NetworkPipeServer([identity.User!.Value], (_, allProcesses, _) =>
        {
            scopes.Add(allProcesses);
            return Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => { }));
        }, (_, allProcesses) => EmptySnapshot() with
        {
            Processes = allProcesses ? [new ProcessNetworkReading(42, 100, 123, 0, null, null)] : []
        }, pipeName, clock);
        var running = server.RunAsync(stop.Token);
        try
        {
            await using var scoped = new NetworkServiceClient(
                await NetworkServiceClient.ConnectProtectedPipeAsync(pipeName, timeout.Token), clock);
            await scoped.SubscribeAsync(timeout.Token);
            Assert.That((await scoped.SnapshotAsync(timeout.Token)).Processes, Is.Empty);

            await using var wide = new NetworkServiceClient(
                await NetworkServiceClient.ConnectProtectedPipeAsync(pipeName, timeout.Token), clock);
            if (isAdministrator)
            {
                await wide.SubscribeAsync(true, timeout.Token);
                var snapshot = await wide.SnapshotAsync(timeout.Token);
                Assert.That(snapshot.AllProcesses, Is.True);
                Assert.That(snapshot.Processes.Single().ProcessId, Is.EqualTo(42));
                Assert.That(scopes, Is.EqualTo(new[] { false, true }));
            }
            else
            {
                Assert.That(async () => await wide.SubscribeAsync(true, timeout.Token),
                    Throws.InstanceOf<IOException>());
                Assert.That(scopes, Is.EqualTo(new[] { false }));
            }

            clock.AdvanceQpc(clock.TimestampFrequency);
            Assert.That((await scoped.SnapshotAsync(timeout.Token)).Processes, Is.Empty);
        }
        finally
        {
            await stop.CancelAsync();
            await running;
        }
    }

    [Test]
    public void FitSnapshot_TruncatesFlowsDeterministicallyWithinProtocolLimit()
    {
        const string endpoint = "[ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff]:65535";
        var flows = Enumerable.Range(0, 8192).Select(index => new ProcessNetworkFlowReading(42, 100,
            TransportProtocol.Udp, $"[ffff:ffff:ffff:ffff:ffff:ffff:ffff:fffe]:{index}", endpoint,
            long.MaxValue, long.MaxValue, 1_000_000, 1_000_000)).ToArray();
        var snapshot = new ProcessNetworkSnapshot(Guid.NewGuid(), 1, 100, 10, 20, 70,
            ProcessNetworkQuality.Provisional, 0, 0,
            Enumerable.Range(1, 8192).Select(id => new ProcessNetworkReading(id, id, 1, 1, 1, 1)).ToArray())
        {
            SubscriptionId = Guid.NewGuid(), FlowTrafficSupported = true,
            FlowQuality = ProcessNetworkQuality.Provisional, Flows = flows
        };

        var fitted = NetworkPipeServer.FitSnapshot(snapshot);

        Assert.Multiple(() =>
        {
            Assert.That(fitted.Flows.Count, Is.LessThan(flows.Length));
            Assert.That(fitted.Flows, Is.EqualTo(flows.Take(fitted.Flows.Count)));
            Assert.That(fitted.FlowQuality.HasFlag(ProcessNetworkQuality.CapacityExceeded), Is.True);
            Assert.That(JsonSerializer.SerializeToUtf8Bytes(new NetworkServiceResponse(NetworkServiceProtocol.Version,
                "ok", fitted)).Length, Is.LessThanOrEqualTo(NetworkServiceProtocol.MaximumMessageBytes));
        });
    }

    [TestCase(ProcessNetworkFailure.None)]
    [TestCase(ProcessNetworkFailure.ClockDiscontinuity)]
    [Category("Integration")]
    public async Task SubscribedClient_ReceivesOnlyItsSnapshotAndDisposesLease(ProcessNetworkFailure failure)
    {
        using var stop = new CancellationTokenSource();
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var subscriptions = 0;
        var releases = 0;
        var snapshot = new ProcessNetworkSnapshot(Guid.NewGuid(), 1, 12, 10, 1, 9,
            (failure == ProcessNetworkFailure.None
                ? ProcessNetworkQuality.Provisional
                : ProcessNetworkQuality.Unavailable) | ProcessNetworkQuality.Incomplete,
            0, 0, []) { Failure = failure, IncompleteReasons = ProcessNetworkIncompleteReason.NativeLoss };
        var pipeName = $"WinMon-NetworkPipeTest-{Guid.NewGuid():N}";
        var server = new NetworkPipeServer(new HashSet<string>(StringComparer.Ordinal) { sid },
            (_, _, _) =>
            {
                subscriptions++;
                return Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => releases++));
            }, (actual, _) =>
            {
                Assert.That(actual, Is.EqualTo(sid));
                return snapshot;
            }, pipeName);
        var running = server.RunAsync(stop.Token);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var client = await NetworkServiceClient.ConnectProtectedPipeAsync(pipeName, timeout.Token);
            using var requestTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await NetworkServiceProtocol.WriteAsync(client,
                new NetworkServiceRequest(NetworkServiceProtocol.Version, "subscribe"), requestTimeout.Token);
            Assert.That(
                (await NetworkServiceProtocol.ReadAsync<NetworkServiceResponse>(client, requestTimeout.Token)).Status,
                Is.EqualTo("ok"));
            await NetworkServiceProtocol.WriteAsync(client,
                new NetworkServiceRequest(NetworkServiceProtocol.Version, "snapshot"), requestTimeout.Token);
            var received =
                (await NetworkServiceProtocol.ReadAsync<NetworkServiceResponse>(client, requestTimeout.Token))
                .Snapshot!;
            Assert.That(received.Generation, Is.EqualTo(snapshot.Generation));
            Assert.That(received.Sequence, Is.EqualTo(snapshot.Sequence));
            Assert.That(received.Processes, Is.Empty);
            Assert.That(received.Failure, Is.EqualTo(failure));
            Assert.That(received.IncompleteReasons, Is.EqualTo(ProcessNetworkIncompleteReason.NativeLoss));
            await NetworkServiceProtocol.WriteAsync(client,
                new NetworkServiceRequest(NetworkServiceProtocol.Version, "unsubscribe"), requestTimeout.Token);
            Assert.That(
                (await NetworkServiceProtocol.ReadAsync<NetworkServiceResponse>(client, requestTimeout.Token)).Status,
                Is.EqualTo("ok"));
            Assert.Multiple(() =>
            {
                Assert.That(subscriptions, Is.EqualTo(1));
                Assert.That(releases, Is.EqualTo(1));
            });
        }
        finally
        {
            stop.Cancel();
            await running.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Test]
    public async Task SnapshotThatFitsUsesTheSameWireBytesWithoutCallingTheTrimmer()
    {
        var snapshot = EmptySnapshot() with
        {
            Flows =
            [
                new ProcessNetworkFlowReading(42, 100, TransportProtocol.Tcp, "127.0.0.1:54321",
                    "127.0.0.1:443", 20, 10, 4, 2)
            ]
        };
        using var expected = new MemoryStream();
        using var actual = new MemoryStream();
        await NetworkServiceProtocol.WriteAsync(expected, new NetworkServiceResponse(1, "ok", snapshot),
            CancellationToken.None);
        await NetworkServiceProtocol.WriteSnapshotAsync(actual, snapshot,
            _ => throw new AssertionException("A response that fits needs no trimming."), CancellationToken.None);
        Assert.That(actual.ToArray(), Is.EqualTo(expected.ToArray()));
    }

    [Test]
    [Category("Integration")]
    public async Task OneUserCannotExhaustSharedConnectionSlots()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var pipeName = $"WinMon-NetworkCapacity-{Guid.NewGuid():N}";
        using var stop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var server = new NetworkPipeServer([identity.User!.Value],
            (_, _, _) => Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => { })),
            (_, _) => EmptySnapshot(), pipeName);
        var running = server.RunAsync(stop.Token);
        var clients = new List<NamedPipeClientStream>();
        try
        {
            for (var index = 0; index < 2; index++)
            {
                var client = await NetworkServiceClient.ConnectProtectedPipeAsync(pipeName, timeout.Token);
                clients.Add(client);
                await NetworkServiceProtocol.WriteAsync(client, new NetworkServiceRequest(1, "subscribe"),
                    timeout.Token);
                Assert.That(
                    (await NetworkServiceProtocol.ReadAsync<NetworkServiceResponse>(client, timeout.Token)).Status,
                    Is.EqualTo("ok"));
            }

            for (var index = 0; index < 2; index++)
            {
                await using var excess = await NetworkServiceClient.ConnectProtectedPipeAsync(pipeName, timeout.Token);
                Assert.That(await excess.ReadAsync(new byte[1], timeout.Token), Is.Zero);
            }

            await NetworkServiceProtocol.WriteAsync(clients[0], new NetworkServiceRequest(1, "status"), timeout.Token);
            Assert.That(
                (await NetworkServiceProtocol.ReadAsync<NetworkServiceResponse>(clients[0], timeout.Token)).Status,
                Is.EqualTo("ok"));
        }
        finally
        {
            foreach (var client in clients) await client.DisposeAsync();
            await stop.CancelAsync();
            try
            {
                await running.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
        }
    }

    [Test]
    [Category("Integration")]
    public async Task ReplacementFailureDisconnectsExistingClientsAndReleasesTheirLeases()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var pipeName = $"WinMon-NetworkListenerFailure-{Guid.NewGuid():N}";
        using var stop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var instances = 0;
        var server = new NetworkPipeServer([sid],
            (_, _, _) => Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => released.TrySetResult())),
            (_, _) => EmptySnapshot(), pipeName, createPipe: first =>
            {
                if (++instances == 3) throw new IOException("Replacement listener failed.");
                return ProtectedServicePipe.CreateServer(pipeName, [sid], sid, 8,
                    NetworkServiceProtocol.MaximumMessageBytes, first);
            });
        var running = server.RunAsync(stop.Token);
        try
        {
            await using var first = await NetworkServiceClient.ConnectProtectedPipeAsync(pipeName, timeout.Token);
            await NetworkServiceProtocol.WriteAsync(first, new NetworkServiceRequest(1, "subscribe"), timeout.Token);
            Assert.That((await NetworkServiceProtocol.ReadAsync<NetworkServiceResponse>(first, timeout.Token)).Status,
                Is.EqualTo("ok"));

            await using var second = await NetworkServiceClient.ConnectProtectedPipeAsync(pipeName, timeout.Token);
            var failure = Assert.ThrowsAsync<IOException>(async () => await running.WaitAsync(timeout.Token));
            Assert.That(failure!.Message, Is.EqualTo("Replacement listener failed."));
            Assert.That(released.Task.IsCompletedSuccessfully, Is.True);
            Assert.That(await first.ReadAsync(new byte[1], timeout.Token), Is.Zero);
        }
        finally
        {
            await stop.CancelAsync();
        }
    }

    [Test]
    [Category("Integration")]
    public async Task ClientThatClosesBeforeTheWaitDoesNotStopTheListener()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var pipeName = $"WinMon-NetworkAbandoned-{Guid.NewGuid():N}";
        using var stop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var instances = 0;
        var server = new NetworkPipeServer([sid],
            (_, _, _) => Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => { })),
            (_, _) => EmptySnapshot(), pipeName, createPipe: first =>
            {
                var pipe = ProtectedServicePipe.CreateServer(pipeName, [sid], sid, 8,
                    NetworkServiceProtocol.MaximumMessageBytes, first);
                if (++instances == 1) AbandonConnection(pipeName);
                return pipe;
            });
        var running = server.RunAsync(stop.Token);
        try
        {
            await using var client = await NetworkServiceClient.ConnectProtectedPipeAsync(pipeName, timeout.Token);
            await NetworkServiceProtocol.WriteAsync(client, new NetworkServiceRequest(1, "subscribe"), timeout.Token);
            Assert.That((await NetworkServiceProtocol.ReadAsync<NetworkServiceResponse>(client, timeout.Token)).Status,
                Is.EqualTo("ok"));
            Assert.That(running.IsCompleted, Is.False);
        }
        finally
        {
            await stop.CancelAsync();
            await running.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static void AbandonConnection(string pipeName)
    {
        using var client = new NamedPipeClientStream(".", pipeName,
            PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.Synchronize, PipeOptions.None,
            TokenImpersonationLevel.Identification, HandleInheritability.None);
        client.Connect(1000);
    }

    [Test]
    public void Protocol_RejectsOversizedFrameBeforeAllocation()
    {
        using var stream = new MemoryStream();
        stream.Write(BitConverter.GetBytes(NetworkServiceProtocol.MaximumMessageBytes + 1));
        stream.Position = 0;
        Assert.That(
            async () => await NetworkServiceProtocol.ReadAsync<NetworkServiceRequest>(stream, CancellationToken.None),
            Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    [Category("Integration")]
    public async Task EachSubscriptionHasItsOwnSequenceRegardlessOfOtherClients()
    {
        using var stop = new CancellationTokenSource();
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var pipeName = $"WinMon-NetworkPipeSequence-{Guid.NewGuid():N}";
        var globalSequence = 100L;
        var generation = Guid.NewGuid();
        using var clock = new CollectorTestClock();
        var server = new NetworkPipeServer([sid],
            (_, _, _) => Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => { })),
            (_, _) => new ProcessNetworkSnapshot(generation, Interlocked.Increment(ref globalSequence), 20, 10, 0, 10,
                ProcessNetworkQuality.Provisional, 0, 0, []), pipeName, clock);
        var running = server.RunAsync(stop.Token);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await using var first = await NetworkServiceClient.ConnectProtectedPipeAsync(pipeName, timeout.Token);
            await using var second = await NetworkServiceClient.ConnectProtectedPipeAsync(pipeName, timeout.Token);

            async Task<ProcessNetworkSnapshot> SubscribeAndRead(NamedPipeClientStream pipe)
            {
                await NetworkServiceProtocol.WriteAsync(pipe, new NetworkServiceRequest(1, "subscribe"), timeout.Token);
                _ = await NetworkServiceProtocol.ReadAsync<NetworkServiceResponse>(pipe, timeout.Token);
                return await Read(pipe);
            }

            async Task<ProcessNetworkSnapshot> Read(NamedPipeClientStream pipe)
            {
                await NetworkServiceProtocol.WriteAsync(pipe, new NetworkServiceRequest(1, "snapshot"), timeout.Token);
                return (await NetworkServiceProtocol.ReadAsync<NetworkServiceResponse>(pipe, timeout.Token)).Snapshot!;
            }

            var one = await SubscribeAndRead(first);
            var two = await SubscribeAndRead(second);
            clock.AdvanceQpc(clock.TimestampFrequency);
            var next = await Read(first);
            Assert.Multiple(() =>
            {
                Assert.That(one.Sequence, Is.EqualTo(1));
                Assert.That(two.Sequence, Is.EqualTo(1));
                Assert.That(next.Sequence, Is.EqualTo(2));
                Assert.That(one.SubscriptionId, Is.Not.EqualTo(Guid.Empty));
                Assert.That(two.SubscriptionId, Is.Not.EqualTo(one.SubscriptionId));
                Assert.That(next.SubscriptionId, Is.EqualTo(one.SubscriptionId));
            });
        }
        finally
        {
            stop.Cancel();
            await running.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private sealed class CallbackDisposable(Action action) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            action();
            return ValueTask.CompletedTask;
        }
    }
}
