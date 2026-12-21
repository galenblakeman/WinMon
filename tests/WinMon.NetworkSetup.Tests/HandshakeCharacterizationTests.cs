using System.IO.Pipes;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

[TestFixture]
[Category("Integration")]
public sealed class HandshakeCharacterizationTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private const string Token = "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789";

    // Request validation, failure replies and acknowledgment are covered in memory by SetupExchangeTests.
    [Test]
    public async Task PreparationFailureReachesTheClientOverThePipeAndReleasesThePackage()
    {
        var original = new SetupFailure("start", 123);
        await using var run = new Handshake(() => throw original);
        await run.Send(new(NetworkSetupWire.Version, Token, "install"));
        var reply = await run.ReadReply();
        Assert.Multiple(() =>
        {
            Assert.That(reply.Phase, Is.EqualTo("failed"));
            Assert.That(reply.FailurePhase, Is.EqualTo("start"));
            Assert.That(reply.ErrorCode, Is.EqualTo(123));
        });
        Assert.That(await run.Failure(), Is.SameAs(original));
        Assert.That(run.PrepareCalls, Is.EqualTo(1));
        await run.AssertEofAndDisposed();
    }

    [Test]
    public async Task PackageOpenFailureIsRethrownBeforeConnecting()
    {
        var original = new InvalidDataException("Owned invalid package");
        var calls = 0;
        var invocation = SetupArguments.Parse([
            "--pipe", NewPipeName(),
            "--token", Token
        ]);
        Exception? actual = null;
        try
        {
            await Program.RunHandshakeAsync(invocation, () =>
            {
                calls++;
                throw original;
            }).WaitAsync(Limit);
        }
        catch (Exception exception)
        {
            actual = exception;
        }

        Assert.That(actual, Is.SameAs(original));
        Assert.That(calls, Is.EqualTo(1));
    }

    private static string NewPipeName()
    {
        return $"{Path.GetFileNameWithoutExtension(SetupPaths.SetupExecutableName)}.{Guid.NewGuid():N}";
    }

    private sealed class Handshake : IAsyncDisposable
    {
        private readonly string _root =
            Path.Combine(Path.GetTempPath(), "WinMon-handshake-" + Guid.NewGuid().ToString("N"));

        private readonly CancellationTokenSource _limit = new(Limit);
        private readonly NetworkSetupPackage _package;
        private readonly Task _connected;
        private readonly Task _run;
        internal NamedPipeServerStream Server { get; }
        internal int PrepareCalls { get; private set; }

        internal Handshake(Action? prepare = null)
        {
            Directory.CreateDirectory(_root);
            var helper = Path.Combine(_root, "helper");
            var archive = Path.Combine(_root, "archive");
            File.WriteAllText(helper, "owned helper");
            File.WriteAllText(archive, "owned archive");
            _package = SetupTestHost.OwnedPackage(helper, archive);
            var name = NewPipeName();
            Server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            _connected = Server.WaitForConnectionAsync(_limit.Token);
            var host = SetupTestHost.Guarded with
            {
                InstallDirectory = Path.Combine(_root, "never-created-install"),
                PrepareParent = () =>
                {
                    PrepareCalls++;
                    prepare?.Invoke();
                    throw new AssertionException("Unexpected setup host boundary.");
                }
            };
            var invocation = SetupArguments.Parse(["--pipe", name, "--token", Token]);
            _run = Program.RunHandshakeAsync(invocation, () => _package, host);
        }

        internal async Task Send(NetworkSetupRequest request)
        {
            // Surface an early client failure instead of masking it with a server timeout.
            if (await Task.WhenAny(_connected, _run).WaitAsync(Limit) == _run) await _run;
            await _connected.WaitAsync(Limit);
            await NetworkSetupWire.WriteAsync(Server, request,
                NetworkSetupWireJsonContext.Default.NetworkSetupRequest, _limit.Token);
        }

        internal async Task<NetworkSetupReply> ReadReply()
        {
            return await NetworkSetupWire.ReadAsync(Server,
                NetworkSetupWireJsonContext.Default.NetworkSetupReply, _limit.Token);
        }

        internal async Task<Exception> Failure()
        {
            try
            {
                await _run.WaitAsync(Limit);
            }
            catch (Exception exception)
            {
                return exception;
            }

            throw new AssertionException("Handshake unexpectedly succeeded.");
        }

        internal async Task AssertEofAndDisposed()
        {
            Assert.That(await Server.ReadAsync(new byte[1], _limit.Token), Is.Zero);
            AssertPackageDisposed();
        }

        internal void AssertPackageDisposed()
        {
            Assert.Multiple(() =>
            {
                Assert.That(_package.HelperStream.CanRead, Is.False);
                Assert.That(_package.ArchiveStream.CanRead, Is.False);
                Assert.That(Directory.Exists(Path.Combine(_root, "never-created-install")), Is.False);
            });
        }

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            try
            {
                await _connected;
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }

            // Observe the existing task even if an assertion failed; never abandon a connected helper.
            try
            {
                await _run;
            }
            catch (Exception)
            {
            }

            _package.Dispose();
            _limit.Dispose();
            Directory.Delete(_root, true);
        }
    }
}
