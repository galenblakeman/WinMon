using System.Diagnostics;
using System.IO;
using System.Reflection;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

[TestFixture]
public sealed class SensorSetupBrokerTests
{
    [TestCase("prepare")]
    [TestCase("archive")]
    [TestCase("helper")]
    [TestCase("policy")]
    [TestCase("protect")]
    [TestCase("inventory")]
    [TestCase("verify")]
    [TestCase("stop")]
    [TestCase("swap")]
    [TestCase("service")]
    [TestCase("registration")]
    [TestCase("pawnio")]
    [TestCase("pawnio-pending")]
    [TestCase("unknown")]
    public async Task ProtocolDefinedFailuresPreservePhaseAndCode(string phase)
    {
        await using var pipe = await Reply(new(NetworkSetupWire.Version, "failed", phase, 5));
        var error = Assert.ThrowsAsync<SensorSetupFailedException>(async () =>
            await SensorSetupBroker.ExpectAsync(pipe, "ready", CancellationToken.None));
        Assert.That(error!.Phase, Is.EqualTo(phase));
        Assert.That(error.ErrorCode, Is.EqualTo(5));
    }

    [TestCase(NetworkSetupWire.Version + 1, "ready", null, 0)]
    [TestCase(NetworkSetupWire.Version, "ready", "service", 0)]
    [TestCase(NetworkSetupWire.Version, "complete", null, 0)]
    [TestCase(NetworkSetupWire.Version, "failed", null, 5)]
    [TestCase(NetworkSetupWire.Version, "failed", "Service", 5)]
    [TestCase(NetworkSetupWire.Version, "failed", "service", 0)]
    public async Task InvalidRepliesAreNotTreatedAsProtocolFailures(int version, string phase, string? failure,
        int code)
    {
        await using var pipe = await Reply(new(version, phase, failure, code));
        Assert.ThrowsAsync<InvalidDataException>(async () =>
            await SensorSetupBroker.ExpectAsync(pipe, "ready", CancellationToken.None));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExchangeCommitsOnlyAfterVerification(bool reject)
    {
        var nonce = new string('a', 64);
        var token = CancellationToken.None;
        using var incoming = new MemoryStream();
        using var outgoing = new MemoryStream();
        using var pipe = new ScriptedStream(incoming, outgoing);
        var context = NetworkSetupWireJsonContext.Default;
        await NetworkSetupWire.WriteAsync(incoming, new NetworkSetupReply(NetworkSetupWire.Version, "ready"),
            context.NetworkSetupReply, token);
        var afterReady = incoming.Position;
        await NetworkSetupWire.WriteAsync(incoming, new NetworkSetupReply(NetworkSetupWire.Version, "complete"),
            context.NetworkSetupReply, token);
        incoming.Position = 0;
        var exchange = SensorSetupBroker.ExchangeAsync(pipe, nonce, "install", async receivedToken =>
        {
            Assert.That(incoming.Position, Is.EqualTo(afterReady));
            outgoing.Position = 0;
            var request = await NetworkSetupWire.ReadAsync(outgoing, context.NetworkSetupRequest, receivedToken);
            Assert.That(request, Is.EqualTo(new NetworkSetupRequest(NetworkSetupWire.Version, nonce, "install")));
            Assert.That(outgoing.Position, Is.EqualTo(outgoing.Length));
            if (reject) throw new InvalidOperationException("Fixture rejected the setup.");
        }, token);
        if (reject)
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () => await exchange);
            Assert.That(incoming.Position, Is.EqualTo(afterReady));
            outgoing.Position = 0;
            await NetworkSetupWire.ReadAsync(outgoing, context.NetworkSetupRequest, token);
            Assert.That(outgoing.Position, Is.EqualTo(outgoing.Length));
        }
        else
        {
            await exchange;
            outgoing.Position = 0;
            await NetworkSetupWire.ReadAsync(outgoing, context.NetworkSetupRequest, token);
            var commit = await NetworkSetupWire.ReadAsync(outgoing, context.NetworkSetupCommit, token);
            Assert.That(commit, Is.EqualTo(new NetworkSetupCommit(NetworkSetupWire.Version, true)));
            Assert.That(incoming.Position, Is.EqualTo(incoming.Length));
        }
    }

    [TestCase("pawnio-pending", true)]
    [TestCase("pawnio", false)]
    [TestCase("service", false)]
    public void CleanupIsDeferredOnlyWhileTheDriverInstallerIsPending(string phase, bool expected)
    {
        Assert.That(SensorSetupBroker.DriverInstallerPending(new SensorSetupFailedException(phase, 5)),
            Is.EqualTo(expected));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CleanupWithoutAnOwnedProcessRemovesTheStagingDirectory(bool pending)
    {
        var temporary = Directory.CreateTempSubdirectory("WinMon-sensor-cleanup-");
        try
        {
            var path = temporary.CreateSubdirectory("staging").FullName;
            File.WriteAllText(Path.Combine(path, "fixture.txt"), "owned by the test");
            var cleanup =
                typeof(SensorSetupBroker).GetMethod("CompleteCleanup", BindingFlags.Static | BindingFlags.NonPublic)!
                    .CreateDelegate<Action<SetupHelperProcess?, string, bool>>();
            cleanup(null, path, pending);
            Assert.That(Directory.Exists(path), Is.False);
            Assert.That(temporary.Exists, Is.True);
        }
        finally
        {
            temporary.Delete(true);
        }
    }

    [Test]
    public void InvalidSetupRequestStopsBeforeLaunchingAnyHelper()
    {
        var broker = new SensorSetupBroker();
        Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await broker.RunAsync("install", null!, CancellationToken.None));
        var task = () => broker.RunAsync("unsupported", _ =>
            throw new AssertionException("An invalid request reached verification."), CancellationToken.None);
        if (SensorSetupBroker.IsAvailable)
            Assert.ThrowsAsync<ArgumentException>(async () => await task());
        else
            Assert.ThrowsAsync<InvalidOperationException>(async () => await task());
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("Install")]
    [TestCase("uninstall")]
    public void UnsupportedOperationIsRejectedBeforeSetup(string? operation)
    {
        var validate = typeof(SensorSetupBroker)
            .GetMethod("ValidateOperation", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Action<string>>();
        var error = Assert.Throws<ArgumentException>(() => validate(operation!));
        Assert.That(error!.ParamName, Is.EqualTo("operation"));
    }

    [TestCase("install")]
    [TestCase("remove")]
    public void SupportedOperationPassesValidation(string operation)
    {
        var validate = typeof(SensorSetupBroker)
            .GetMethod("ValidateOperation", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Action<string>>();
        Assert.DoesNotThrow(() => validate(operation));
    }

    [Test]
    public void CancelledExtractionLeavesNoFilesInItsOwnedDirectory()
    {
        var temporary = Directory.CreateTempSubdirectory("WinMon-sensor-extract-");
        try
        {
            var extract = typeof(SensorSetupBroker).GetMethod("Extract", BindingFlags.Static | BindingFlags.NonPublic)!
                .CreateDelegate<Action<string, CancellationToken>>();
            var staging = Path.Combine(temporary.FullName, "staging");
            Assert.Throws<OperationCanceledException>(() => extract(staging, new CancellationToken(true)));
            Assert.That(Directory.Exists(staging), Is.True);
            Assert.That(Directory.EnumerateFileSystemEntries(staging), Is.Empty);
        }
        finally
        {
            temporary.Delete(true);
        }
    }

    private static async Task<MemoryStream> Reply(NetworkSetupReply reply)
    {
        var stream = new MemoryStream();
        await NetworkSetupWire.WriteAsync(stream, reply, NetworkSetupWireJsonContext.Default.NetworkSetupReply,
            CancellationToken.None);
        stream.Position = 0;
        return stream;
    }

    private sealed class ScriptedStream(MemoryStream incoming, MemoryStream outgoing) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            outgoing.Flush();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return incoming.Read(buffer, offset, count);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            outgoing.Write(buffer, offset, count);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }
    }
}
