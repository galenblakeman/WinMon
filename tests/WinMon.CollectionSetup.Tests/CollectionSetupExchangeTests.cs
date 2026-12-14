using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.NetworkSetup;

namespace WinMon.CollectionSetup.Tests;

public sealed class CollectionSetupExchangeTests
{
    private static readonly string Token = new('0', 64);
    private static readonly SetupArguments Invocation = new(null, new byte[32], false, null);

    [Test]
    public void PackageLoadingRejectsTheTestHostBeforeReadingAServiceBundle()
    {
        Assert.That(() => Program.OpenOwnPackage(), Throws.TypeOf<UnauthorizedAccessException>()
            .With.Message.EqualTo("Untrusted setup executable name."));
    }

    [TestCase(2, false, "clear")]
    [TestCase(1, true, "clear")]
    [TestCase(1, false, "not-an-operation")]
    public async Task RejectsInvalidRequestsBeforeResolvingOrPreparingTheOperation(int version, bool wrongToken,
        string operation)
    {
        using var wire = await ExchangeAsync(new(version, wrongToken ? new string('1', 64) : Token, operation));
        Assert.That(async () => await Program.ExchangeSetupRequestAsync(wire, Invocation,
                () => Assert.Fail("Invalid requests must be rejected before the process recheck."),
                _ => throw new AssertionException("Invalid requests must not prepare an operation."), CancellationToken.None),
            Throws.TypeOf<UnauthorizedAccessException>());
        Assert.That(wire.Length, Is.Zero);
    }

    [TestCase(1, true)]
    [TestCase(1, false)]
    [TestCase(2, true)]
    public async Task OnlyAValidAcknowledgmentCommitsAndBothPathsReleaseTheLease(int version, bool commit)
    {
        var accepted = version == NetworkSetupWire.Version && commit;
        var events = new List<string>();
        using var wire = await ExchangeAsync(new(NetworkSetupWire.Version, Token, "clear"), new(version, commit));
        Task Apply() => Program.ExchangeSetupRequestAsync(wire, Invocation, () => events.Add("identity"), operation =>
        {
            Assert.That(operation, Is.EqualTo("clear"));
            return Task.FromResult(SetupTransaction.Start(() => events.Add("prepare"),
                () => events.Add("rollback"), () => events.Add("commit"), new Lease(events)));
        }, CancellationToken.None);

        if (accepted) await Apply();
        else Assert.That(async () => await Apply(), Throws.TypeOf<OperationCanceledException>());

        Assert.That(events, Is.EqualTo(new[] { "identity", "prepare", "identity",
            accepted ? "commit" : "rollback", "release" }));
        using var replies = new MemoryStream(wire.ToArray());
        Assert.That((await ReadReplyAsync(replies)).Phase, Is.EqualTo("ready"));
        if (accepted) Assert.That((await ReadReplyAsync(replies)).Phase, Is.EqualTo("complete"));
        Assert.That(replies.Position, Is.EqualTo(replies.Length));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FailureReplyPreservesTheOriginalErrorEvenIfWritingTheReplyFails(bool replyFails)
    {
        using var wire = await ExchangeAsync(new(NetworkSetupWire.Version, Token, "disable"));
        wire.BlockWrites = replyFails;
        var failure = new SetupFailure("policy", 5);
        var actual = Assert.ThrowsAsync<SetupFailure>(() => Program.ExchangeSetupRequestAsync(wire, Invocation,
            () => { }, _ => throw failure, CancellationToken.None));

        Assert.That(actual, Is.SameAs(failure));
        if (replyFails) Assert.That(wire.Length, Is.Zero);
        else
        {
            using var replies = new MemoryStream(wire.ToArray());
            Assert.That(await ReadReplyAsync(replies), Is.EqualTo(new NetworkSetupReply(
                NetworkSetupWire.Version, "failed", "policy", 5)));
        }
    }

    private static ValueTask<NetworkSetupReply> ReadReplyAsync(Stream stream) => NetworkSetupWire.ReadAsync(stream,
        NetworkSetupWireJsonContext.Default.NetworkSetupReply, CancellationToken.None);

    [Test]
    public async Task FailureReplyCarriesBoundedOriginalExceptionDetails()
    {
        using var wire = await ExchangeAsync(new(1, Token, "install"));
        var original = new FileNotFoundException(new string('界', 1000));
        Assert.ThrowsAsync<SetupFailure>(() => Program.ExchangeSetupRequestAsync(wire, Invocation, () => { },
            _ => throw SetupFailure.Wrap("prepare", original), default));
        using var replies = new MemoryStream(wire.ToArray());
        var reply = await ReadReplyAsync(replies);
        Assert.That(reply.FailureMessage, Is.EqualTo(new string('界', 256)));
        Assert.That(reply.ErrorCode, Is.EqualTo(original.HResult));
        Assert.That(reply.FailurePhase, Is.EqualTo("prepare"));
    }

    private static async Task<DuplexFixture> ExchangeAsync(NetworkSetupRequest request, NetworkSetupCommit? commit = null)
    {
        using var incoming = new MemoryStream();
        await NetworkSetupWire.WriteAsync(incoming, request, NetworkSetupWireJsonContext.Default.NetworkSetupRequest,
            CancellationToken.None);
        if (commit is not null)
            await NetworkSetupWire.WriteAsync(incoming, commit, NetworkSetupWireJsonContext.Default.NetworkSetupCommit,
                CancellationToken.None);
        return new DuplexFixture(incoming.ToArray());
    }

    private sealed class Lease(List<string> events) : IDisposable
    {
        public void Dispose() => events.Add("release");
    }

    private sealed class DuplexFixture(byte[] incoming) : MemoryStream
    {
        private readonly MemoryStream _incoming = new(incoming);
        internal bool BlockWrites { get; set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _incoming.ReadAsync(buffer, cancellationToken);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            BlockWrites ? ValueTask.FromException(new IOException("Reply failed.")) : base.WriteAsync(buffer, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing) _incoming.Dispose();
            base.Dispose(disposing);
        }
    }
}
