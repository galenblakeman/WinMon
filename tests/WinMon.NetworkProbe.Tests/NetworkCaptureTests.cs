using NUnit.Framework;

namespace WinMon.NetworkProbe.Tests;

[TestFixture]
public sealed class NetworkCaptureTests
{
    [TestCase(30L, 20L, true)]
    [TestCase(29L, 19L, true)]
    [TestCase(31L, 20L, false)]
    [TestCase(30L, 21L, false)]
    public void DrainRequiresBothByteTargetsToBeReached(long sent, long received, bool reached)
    {
        var snapshot = new CaptureSnapshot([
            new(42, 100, true, false, true, 30),
            new(42, 100, true, false, false, 20),
            new(42, 100, true, true, true, 100),
            new(42, 100, false, false, false, 100)
        ], 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        Assert.That(NetworkCapture.ReachedByteTargets(snapshot, true, false, sent, received), Is.EqualTo(reached));
    }

    [TestCase(true, false, true, 30L)]
    [TestCase(true, true, false, 7L)]
    [TestCase(false, false, true, 9L)]
    [TestCase(false, true, false, 11L)]
    [TestCase(true, false, false, 0L)]
    public void Count_CombinesOnlyTheSelectedProtocolFamilyAndDirection(bool tcp, bool ipv6, bool send, long expected)
    {
        var snapshot = new CaptureSnapshot([
            new(42, 100, true, false, true, 10),
            new(43, 200, true, false, true, 20),
            new(42, 100, true, true, false, 7),
            new(42, 100, false, false, true, 9),
            new(42, 100, false, true, false, 11)
        ], 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        Assert.That(NetworkCapture.Count(snapshot, tcp, ipv6, send), Is.EqualTo(expected));
    }
}
