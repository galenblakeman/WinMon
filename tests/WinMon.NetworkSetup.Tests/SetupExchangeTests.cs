using MonCore.Windows.Monitoring;
using NUnit.Framework;
using Win32Exception = System.ComponentModel.Win32Exception;

namespace WinMon.NetworkSetup.Tests;

// Program.ExchangeSetupRequestAsync has no per-service code; HandshakeCharacterizationTests keeps one pipe round trip.
public sealed class SetupExchangeTests
{
    private const string Token = "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789";
    private static readonly SetupArguments Invocation = new(null, Convert.FromHexString(Token), false, null);

    [TestCase("version")]
    [TestCase("mismatch")]
    [TestCase("short")]
    [TestCase("nonhex")]
    [TestCase("null-token")]
    [TestCase("operation")]
    [TestCase("uppercase-operation")]
    [TestCase("null-operation")]
    public async Task InvalidRequestsAreRejectedWithoutAReplyBeforeTheRequesterCheckOrPreparation(string invalid)
    {
        var request = new NetworkSetupRequest(NetworkSetupWire.Version, Token, "install");
        request = invalid switch
        {
            "version" => request with { Version = NetworkSetupWire.Version + 1 },
            "mismatch" => request with { Token = new string('0', 64) },
            "short" => request with { Token = Token[..63] },
            "nonhex" => request with { Token = new string('z', 64) },
            "null-token" => request with { Token = null! },
            "operation" => request with { Operation = "revoke" },
            "uppercase-operation" => request with { Operation = "INSTALL" },
            "null-operation" => request with { Operation = null! },
            _ => throw new AssertionException("Unknown invalid request.")
        };
        using var wire = await ExchangeAsync(request);
        Assert.That(async () => await Program.ExchangeSetupRequestAsync(wire, Invocation,
                () => Assert.Fail("Invalid requests must be rejected before the process recheck."),
                _ => throw new AssertionException("Invalid requests must not prepare an operation."),
                CancellationToken.None),
            Throws.TypeOf<UnauthorizedAccessException>().With.Message.EqualTo("Invalid setup request."));
        Assert.That(wire.Length, Is.Zero);
    }

    [TestCase(1, true)]
    [TestCase(1, false)]
    [TestCase(2, true)]
    public async Task OnlyAValidAcknowledgmentCommitsAndBothPathsReleaseTheLease(int version, bool commit)
    {
        var accepted = version == NetworkSetupWire.Version && commit;
        var events = new List<string>();
        using var wire = await ExchangeAsync(new(NetworkSetupWire.Version, Token, "install"), new(version, commit));
        Task Apply() => Program.ExchangeSetupRequestAsync(wire, Invocation, () => events.Add("identity"), operation =>
        {
            Assert.That(operation, Is.EqualTo("install"));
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

    [TestCase("install", "win32")]
    [TestCase("remove", "win32")]
    [TestCase("install", "staged")]
    [TestCase("remove", "aggregate")]
    [TestCase("install", "managed")]
    public async Task PreparationFailuresSendStructuredDetailsAndRethrowTheOriginal(string operation, string kind)
    {
        Exception original = kind switch
        {
            "win32" => new Win32Exception(5, "Owned failure"),
            "staged" => new SetupFailure("start", 123),
            "aggregate" => new AggregateException(new InvalidOperationException("first"),
                new AggregateException(new SetupFailure("registration", 456))),
            "managed" => new IOException("Owned failure"),
            _ => throw new AssertionException("Unknown failure.")
        };
        // Hex casing is accepted by the fixed-time token comparison.
        using var wire = await ExchangeAsync(new(NetworkSetupWire.Version, Token.ToUpperInvariant(), operation));
        var actual = Assert.CatchAsync(() => Program.ExchangeSetupRequestAsync(wire, Invocation, () => { },
            _ => throw original, CancellationToken.None));

        Assert.That(actual, Is.SameAs(original));
        using var replies = new MemoryStream(wire.ToArray());
        var reply = await ReadReplyAsync(replies);
        Assert.Multiple(() =>
        {
            Assert.That(reply.Version, Is.EqualTo(NetworkSetupWire.Version));
            Assert.That(reply.Phase, Is.EqualTo("failed"));
            Assert.That(reply.FailurePhase, Is.EqualTo(kind switch
            {
                "staged" => "start", "aggregate" => "registration", _ => "unknown"
            }));
            Assert.That(reply.ErrorCode, Is.EqualTo(kind switch
            {
                "win32" => 5, "staged" => 123, "aggregate" => 456, _ => original.HResult
            }));
        });
    }

    [Test]
    public async Task PreparationCancellationKeepsItsIdentityAndDoesNotSendAFailedReply()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var original = new OperationCanceledException("Owned cancellation", cancellation.Token);
        using var wire = await ExchangeAsync(new(NetworkSetupWire.Version, Token, "remove"));
        var actual = Assert.CatchAsync(() => Program.ExchangeSetupRequestAsync(wire, Invocation, () => { },
            _ => throw original, CancellationToken.None));

        Assert.That(actual, Is.SameAs(original));
        Assert.That(wire.Length, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FailureReplyPreservesTheOriginalErrorEvenIfWritingTheReplyFails(bool replyFails)
    {
        using var wire = await ExchangeAsync(new(NetworkSetupWire.Version, Token, "remove"));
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

    [Test]
    public async Task FailureReplyCarriesBoundedOriginalExceptionDetails()
    {
        using var wire = await ExchangeAsync(new(NetworkSetupWire.Version, Token, "install"));
        var original = new FileNotFoundException(new string('界', 1000));
        Assert.ThrowsAsync<SetupFailure>(() => Program.ExchangeSetupRequestAsync(wire, Invocation, () => { },
            _ => throw SetupFailure.Wrap("prepare", original), default));
        using var replies = new MemoryStream(wire.ToArray());
        var reply = await ReadReplyAsync(replies);
        Assert.That(reply.FailureMessage, Is.EqualTo(new string('界', 256)));
        Assert.That(reply.ErrorCode, Is.EqualTo(original.HResult));
        Assert.That(reply.FailurePhase, Is.EqualTo("prepare"));
    }

    private static ValueTask<NetworkSetupReply> ReadReplyAsync(Stream stream) => NetworkSetupWire.ReadAsync(stream,
        NetworkSetupWireJsonContext.Default.NetworkSetupReply, CancellationToken.None);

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
