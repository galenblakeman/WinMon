using System.Buffers.Binary;
using System.Runtime.InteropServices;
using NUnit.Framework;

namespace WinMon.NetworkProbe.Tests;

[TestFixture]
public sealed class NetworkCaptureAccountingCharacterizationTests
{
    private const int Worker = 42;
    private const long Creation = 123;
    private static readonly DateTime Started = SyntheticTraceEvent.SessionStartUtc;

    [TestCase(0)]
    [TestCase(43)]
    [TestCase(int.MaxValue)]
    public void ForeignProcessEventsCountOnlyTowardTheGlobalTotal(int pid)
    {
        using var capture = new PassiveCapture();
        using var packet = Packet(pid, 0, clock: false, payload: []);
        capture.Capture.Add(packet.Data, 0, true, false, true);
        Check(capture.ReadAccounting(), 1, 0);
    }

    [Test]
    public void UnsupportedWorkerVersionReturnsBeforePayloadSizeAndTimestampChecks()
    {
        using var capture = new PassiveCapture();
        using var packet = Packet(version: 0, clock: false, payload: []);
        capture.Capture.Add(packet.Data, 0, true, false, true);
        Check(capture.ReadAccounting(), 1, 0, unsupported: 1);
    }

    [TestCase(1)]
    [TestCase(255)]
    public void SupportedVersionBoundaryAndLaterVersionsAttributeBytes(int version)
    {
        using var capture = new PassiveCapture();
        using var packet = Packet(version: (byte)version);
        capture.Capture.Add(packet.Data, 11, true, false, true);
        Check(capture.ReadAccounting(), 1, 1, rows: [new(Worker, Creation, true, false, true, 11)]);
    }

    [TestCase(false, false, false)]
    [TestCase(false, false, true)]
    [TestCase(false, true, false)]
    [TestCase(false, true, true)]
    [TestCase(true, false, false)]
    [TestCase(true, false, true)]
    [TestCase(true, true, false)]
    [TestCase(true, true, true)]
    public void EachProtocolFamilyAndDirectionAccumulatesOnlyItsOwnBytes(bool tcp, bool ipv6, bool send)
    {
        using var capture = new PassiveCapture();
        using var packet = Packet();
        capture.Capture.Add(packet.Data, 10, tcp, ipv6, send);
        capture.Capture.Add(packet.Data, 15, tcp, ipv6, send);
        Check(capture.ReadAccounting(), 2, 1, rows: [new(Worker, Creation, tcp, ipv6, send, 25)]);
    }

    [Test]
    public void PayloadIdentityIsCheckedOnceForEachOfTheEightIndependentKinds()
    {
        using var capture = new PassiveCapture();
        using var mismatch = Packet(payload: PidBytes(Worker + 1));
        using var shortRepeat = Packet(payload: []);
        var expected = new List<NetworkLedgerRow>();
        foreach (var tcp in new[] { false, true })
        foreach (var ipv6 in new[] { false, true })
        foreach (var send in new[] { false, true })
        {
            capture.Capture.Add(mismatch.Data, 5, tcp, ipv6, send);
            capture.Capture.Add(shortRepeat.Data, 7, tcp, ipv6, send);
            expected.Add(new(Worker, Creation, tcp, ipv6, send, 12));
        }

        Check(capture.ReadAccounting(), 16, 8, 8, rows: expected);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(3)]
    public void ShortPayloadsRecordAMismatchWithoutDroppingAttributedBytes(int length)
    {
        using var capture = new PassiveCapture();
        using var packet = Packet(payload: PidBytes(Worker)[..length]);
        capture.Capture.Add(packet.Data, 9, false, true, false);
        Check(capture.ReadAccounting(), 1, 1, 1, rows: [new(Worker, Creation, false, true, false, 9)]);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ZeroSizedEventsCheckPayloadIdentityButNeverReadTheTimestamp(bool mismatch)
    {
        using var capture = new PassiveCapture();
        using var packet = Packet(payload: PidBytes(mismatch ? Worker + 1 : Worker), clock: false);
        capture.Capture.Add(packet.Data, 0, true, true, false);
        Check(capture.ReadAccounting(), 1, 1, mismatch ? 1 : 0, 1);
    }

    [TestCase(-1)]
    [TestCase(int.MinValue)]
    public void NegativeSizesBecomeUnattributedRatherThanZeroSizedEvents(int size)
    {
        using var capture = new PassiveCapture();
        using var packet = Packet();
        capture.Capture.Add(packet.Data, size, true, false, true);
        Check(capture.ReadAccounting(), 1, 1, unattributed: 1);
    }

    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(1)]
    public void AttributionStartsStrictlyAfterTheWorkerLifetimeBoundary(int milliseconds)
    {
        using var capture = new PassiveCapture();
        using var packet = Packet(timestamp: 1000 + milliseconds);
        capture.Capture.Add(packet.Data, 5, true, false, true);
        Check(capture.ReadAccounting(), 1, 1, unattributed: milliseconds <= 0 ? 1 : 0,
            rows: milliseconds <= 0 ? [] : [new(Worker, Creation, true, false, true, 5)]);
    }

    [Test]
    public async Task ConcurrentCallbacksKeepTotalsBytesAndOneTimePayloadChecksConsistent()
    {
        using var capture = new PassiveCapture();
        using var packet = Packet();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var index = 0; index < 250; index++) capture.Capture.Add(packet.Data, 1, false, false, true);
        })));
        Check(capture.ReadAccounting(), 1000, 1, rows: [new(Worker, Creation, false, false, true, 1000)]);
    }

    [Test]
    public void PassiveCaptureCanBeDisposedTwiceWithoutStartingAConsumer()
    {
        using var capture = new PassiveCapture();
        Check(capture.ReadAccounting(), 0, 0);
        Assert.DoesNotThrow(capture.Capture.Dispose);
        Assert.DoesNotThrow(capture.Capture.Dispose);
        capture.AssertInactive();
    }

    [Test]
    [Category("Integration")]
    public void SnapshotBeforeActivationReportsTheMissingNativeSessionWithoutStartingIt()
    {
        using var capture = new PassiveCapture();
        var error = Assert.Throws<COMException>(() => capture.Capture.Snapshot());
        Assert.That(error!.HResult, Is.EqualTo(unchecked((int)0x80071069)));
        capture.AssertInactive();
    }

    private static byte[] PidBytes(int pid)
    {
        var bytes = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, pid);
        return bytes;
    }

    private static void Check(CaptureSnapshot actual, long events, int kinds, long mismatches = 0,
        long zero = 0, long unsupported = 0, long unattributed = 0, IReadOnlyList<NetworkLedgerRow>? rows = null)
    {
        Assert.Multiple(() =>
        {
            Assert.That(actual.NetworkEvents, Is.EqualTo(events));
            Assert.That(actual.PayloadKindsChecked, Is.EqualTo(kinds));
            Assert.That(actual.PayloadPidMismatches, Is.EqualTo(mismatches));
            Assert.That(actual.ZeroSizeWorkerEvents, Is.EqualTo(zero));
            Assert.That(actual.UnsupportedWorkerEvents, Is.EqualTo(unsupported));
            Assert.That(actual.UnattributedWorkerEvents, Is.EqualTo(unattributed));
            Assert.That(actual.WorkerStarts, Is.Zero);
            Assert.That(actual.WorkerStops, Is.Zero);
            Assert.That(actual.Rows, Is.EquivalentTo(rows ?? []));
        });
    }

    private sealed class PassiveCapture : IDisposable
    {
        internal NetworkCapture Capture { get; } = new(Worker, Creation, Started);

        internal CaptureSnapshot ReadAccounting()
        {
            // Pass explicit loss totals so the production projection can run without a native session.
            var snapshot = Capture.Snapshot(default);
            AssertInactive();
            return snapshot;
        }

        internal void AssertInactive()
        {
            Assert.That(Capture.SessionIsActive, Is.False);
        }

        public void Dispose()
        {
            try
            {
                AssertInactive();
            }
            finally
            {
                Capture.Dispose();
            }
        }
    }

    private static SyntheticTraceEvent Packet(int pid = Worker, byte version = 1, long timestamp = 2000,
        bool clock = true, byte[]? payload = null)
    {
        return new SyntheticTraceEvent(version, pid, timestamp, clock, payload ?? PidBytes(Worker));
    }
}
