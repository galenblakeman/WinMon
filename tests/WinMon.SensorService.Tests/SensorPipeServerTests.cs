using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.SensorService.Tests;

[TestFixture]
public sealed class SensorPipeServerTests
{
    [Test]
    [Category("Integration")]
    public async Task OneUserCannotExhaustSharedConnectionSlots()
    {
        await using var server = new ServerScope([CurrentSid()]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var first = await server.ConnectAsync();
        await using var second = await server.ConnectAsync();
        Assert.That((await ExchangeAsync(first, "status", timeout.Token)).Status, Is.EqualTo("ok"));
        Assert.That((await ExchangeAsync(second, "status", timeout.Token)).Status, Is.EqualTo("ok"));
        await using var excess = await server.ConnectAsync();
        Assert.That(await excess.ReadAsync(new byte[1], timeout.Token), Is.Zero);
    }

    [Test]
    [Category("Integration")]
    public async Task AllowedSid_CanSubscribeReadAndUnsubscribeWithOneLease()
    {
        var released = 0;
        await using var server = new ServerScope([CurrentSid()], (_, _) =>
            Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => Interlocked.Increment(ref released))));
        await using var client = await server.ConnectAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.That((await ExchangeAsync(client, "subscribe", timeout.Token)).Status, Is.EqualTo("ok"));
        var snapshot = (await ExchangeAsync(client, "snapshot", timeout.Token)).Snapshot!;
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Quality, Is.EqualTo(SensorServiceQuality.Complete));
            Assert.That(snapshot.CpuTemperature!.Celsius, Is.EqualTo(51));
            Assert.That(snapshot.CpuPackagePower?.Watts, Is.EqualTo(42.5));
            Assert.That(snapshot.Sensors?.Single(),
                Is.EqualTo(new HardwareSensorReading(HardwareSensorKind.BoardTemperature, null, "VRM", 43,
                    snapshot.UpdatedAt)));
        });
        Assert.That((await ExchangeAsync(client, "unsubscribe", timeout.Token)).Status, Is.EqualTo("ok"));
        Assert.That(released, Is.EqualTo(1));
    }

    [Test]
    [Category("Integration")]
    public async Task SnapshotLargerThanTheNativeBufferStillTraversesThePipe()
    {
        var now = Stopwatch.GetTimestamp();
        var name = new string('\u3042', 256);
        var sensors = Enumerable.Range(0, SensorSnapshotValidation.MaximumHardwareSensors)
            .Select(index =>
                new HardwareSensorReading(HardwareSensorKind.GpuTemperature, $"gpu/{index}", name, 55, now))
            .ToArray();
        var snapshot = new SensorCollectorSnapshot(Guid.NewGuid(), 1, now, Stopwatch.Frequency,
            SensorCollectorQuality.Partial) { Sensors = sensors };
        await using var server = new ServerScope([CurrentSid()], snapshot: snapshot);
        await using var client = await server.ConnectAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.That(client.InBufferSize, Is.LessThan(SensorServiceProtocol.MaximumMessageBytes));
        Assert.That(JsonSerializer.SerializeToUtf8Bytes(sensors).Length, Is.GreaterThan(client.InBufferSize));
        Assert.That((await ExchangeAsync(client, "subscribe", timeout.Token)).Status, Is.EqualTo("ok"));
        var response = await ExchangeAsync(client, "snapshot", timeout.Token);
        Assert.That(response.Snapshot?.Sensors, Is.EqualTo(sensors));
    }

    [Test]
    [Category("Integration")]
    public async Task FailedSnapshotCarriesTheServiceRestartRequirement()
    {
        var failed = new SensorCollectorSnapshot(Guid.NewGuid(), 2, Stopwatch.GetTimestamp(), Stopwatch.Frequency,
            SensorCollectorQuality.Failed, FailureReason: "update timed out") { RestartRequired = true };
        await using var server = new ServerScope([CurrentSid()], snapshot: failed);
        await using var client = await server.ConnectAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await ExchangeAsync(client, "subscribe", timeout.Token);
        var result = (await ExchangeAsync(client, "snapshot", timeout.Token)).Snapshot;
        Assert.That(result?.RestartRequired, Is.True);
        Assert.That(result?.Quality, Is.EqualTo(SensorServiceQuality.Failed));
    }

    [Test]
    [Category("Integration")]
    public async Task UnlistedSid_CannotIssueRequestsOnTheProtectedPipe()
    {
        await using var server = new ServerScope(["S-1-5-21-1-2-3-1001"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client =
            new NamedPipeClientStream(".", server.Name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(timeout.Token);
        // Rejection can close the connection before the write completes or while the client awaits a reply.
        Assert.That(async () => await ExchangeAsync(client, "status", timeout.Token),
            Throws.InstanceOf<IOException>());
    }

    [Test]
    [Category("Integration")]
    public async Task IncompatibleVersion_ReportsVersionAndDoesNotLease()
    {
        var subscribed = false;
        await using var server = new ServerScope([CurrentSid()], (_, _) =>
        {
            subscribed = true;
            return Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => { }));
        });
        await using var client = await server.ConnectAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await SensorServiceProtocol.WriteAsync(client,
            new SensorServiceRequest(SensorServiceProtocol.Version + 1, "subscribe"), timeout.Token);
        var response = await SensorServiceProtocol.ReadAsync<SensorServiceResponse>(client, timeout.Token);
        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("version-mismatch"));
            Assert.That(response.Version, Is.EqualTo(SensorServiceProtocol.Version));
            Assert.That(subscribed, Is.False);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task ControlRequestLimit_ClosesOnlyTheOffendingConnection()
    {
        await using var server = new ServerScope([CurrentSid()]);
        await using var client = await server.ConnectAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        for (var index = 0; index < 16; index++)
            Assert.That((await ExchangeAsync(client, "status", timeout.Token)).Status, Is.EqualTo("ok"));
        Assert.That(async () => await ExchangeAsync(client, "status", timeout.Token),
            Throws.InstanceOf<EndOfStreamException>());
        await using var next = await server.ConnectAsync();
        Assert.That((await ExchangeAsync(next, "status", timeout.Token)).Status, Is.EqualTo("ok"));
    }

    [Test]
    [Category("Integration")]
    public async Task SnapshotRateLimit_ClosesOnlyTheConnectionThatRequestsTwiceWithinOneSecond()
    {
        await using var server = new ServerScope([CurrentSid()]);
        await using var client = await server.ConnectAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.That((await ExchangeAsync(client, "subscribe", timeout.Token)).Status, Is.EqualTo("ok"));
        Assert.That((await ExchangeAsync(client, "snapshot", timeout.Token)).Status, Is.EqualTo("ok"));
        Assert.That(async () => await ExchangeAsync(client, "snapshot", timeout.Token),
            Throws.InstanceOf<EndOfStreamException>());

        await using var next = await server.ConnectAsync();
        Assert.That((await ExchangeAsync(next, "status", timeout.Token)).Status, Is.EqualTo("ok"));
    }

    [Test]
    [Category("Integration")]
    public async Task DisconnectAfterSubscription_ReleasesTheLeaseWithoutAnExplicitUnsubscribe()
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new ServerScope([CurrentSid()], (_, _) =>
            Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => released.TrySetResult())));
        var client = await server.ConnectAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.That((await ExchangeAsync(client, "subscribe", timeout.Token)).Status, Is.EqualTo("ok"));

        await client.DisposeAsync();
        await released.Task.WaitAsync(timeout.Token);
        Assert.That(released.Task.IsCompletedSuccessfully, Is.True);
    }

    [Test]
    [Category("Integration")]
    public async Task ListenerFailure_CancelsAnActiveSubscriptionBeforeReportingTheError()
    {
        var name = "WinMon-SensorPipeTest-" + Guid.NewGuid().ToString("N");
        var user = CurrentSid();
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var creates = 0;
        var failure = new IOException("Cannot create the replacement listener.");
        var server = new SensorPipeServer([user], (_, _) =>
                Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => released.TrySetResult())),
            _ => throw new InvalidOperationException(), name, first =>
            {
                if (++creates == 3) throw failure;
                return ProtectedServicePipe.CreateServer(name, [user], user, 8, 4096, first);
            });
        using var stop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var running = server.RunAsync(stop.Token);
        try
        {
            await using var first = await ConnectAsync(name);
            Assert.That((await ExchangeAsync(first, "subscribe", timeout.Token)).Status, Is.EqualTo("ok"));
            await using var second = await ConnectAsync(name);

            var error = Assert.ThrowsAsync<IOException>(async () => await running.WaitAsync(timeout.Token));
            Assert.That(error, Is.SameAs(failure));
            Assert.That(released.Task.IsCompletedSuccessfully, Is.True);
        }
        finally
        {
            stop.Cancel();
            try
            {
                await running.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (IOException)
            {
            }
        }
    }

    [Test]
    [Category("Integration")]
    public async Task ClientThatClosesBeforeTheWait_DoesNotStopTheListener()
    {
        var name = "WinMon-SensorPipeTest-" + Guid.NewGuid().ToString("N");
        var user = CurrentSid();
        var creates = 0;
        var server = new SensorPipeServer([user],
            (_, _) => Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => { })),
            _ => throw new InvalidOperationException(), name, first =>
            {
                var pipe = ProtectedServicePipe.CreateServer(name, [user], user, 8, 4096, first);
                if (++creates == 1) AbandonConnection(name);
                return pipe;
            });
        using var stop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var running = server.RunAsync(stop.Token);
        try
        {
            await using var client = await ConnectAsync(name);
            Assert.That((await ExchangeAsync(client, "subscribe", timeout.Token)).Status, Is.EqualTo("ok"));
            Assert.That(running.IsCompleted, Is.False);
        }
        finally
        {
            stop.Cancel();
            try
            {
                await running.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private static void AbandonConnection(string name)
    {
        using var client = new NamedPipeClientStream(".", name,
            PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.Synchronize, PipeOptions.None,
            TokenImpersonationLevel.Identification, HandleInheritability.None);
        client.Connect(1000);
    }

    private static async Task<SensorServiceResponse> ExchangeAsync(Stream stream, string operation,
        CancellationToken token)
    {
        await SensorServiceProtocol.WriteAsync(stream,
            new SensorServiceRequest(SensorServiceProtocol.Version, operation), token);
        return await SensorServiceProtocol.ReadAsync<SensorServiceResponse>(stream, token);
    }

    private static string CurrentSid()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        return identity.User!.Value;
    }

    private static async Task<NamedPipeClientStream> ConnectAsync(string name)
    {
        var client = new NamedPipeClientStream(".", name,
            PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadPermissions |
            PipeAccessRights.Synchronize, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification,
            HandleInheritability.None);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(timeout.Token);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private sealed class ServerScope : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _running;
        internal string Name { get; } = "WinMon-SensorPipeTest-" + Guid.NewGuid().ToString("N");

        internal ServerScope(IReadOnlyCollection<string> users,
            Func<string, CancellationToken, Task<IAsyncDisposable>>? subscribe = null,
            SensorCollectorSnapshot? snapshot = null)
        {
            var now = Stopwatch.GetTimestamp();
            snapshot ??= new SensorCollectorSnapshot(Guid.NewGuid(), 1, now, Stopwatch.Frequency,
                SensorCollectorQuality.Complete, new SensorReading("cpu/0", "CPU", "package", "CPU Package", 51,
                    "test", now))
            {
                CpuPackagePower = new(42.5, now),
                Sensors = [new(HardwareSensorKind.BoardTemperature, null, "VRM", 43, now)]
            };
            var server = new SensorPipeServer(users,
                subscribe ?? ((_, _) => Task.FromResult<IAsyncDisposable>(new CallbackDisposable(() => { }))),
                _ => snapshot, Name);
            _running = server.RunAsync(_stop.Token);
        }

        internal Task<NamedPipeClientStream> ConnectAsync()
        {
            return SensorPipeServerTests.ConnectAsync(Name);
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            try
            {
                await _running.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                _stop.Dispose();
            }
        }
    }

    private sealed class CallbackDisposable(Action release) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            release();
            return ValueTask.CompletedTask;
        }
    }
}
