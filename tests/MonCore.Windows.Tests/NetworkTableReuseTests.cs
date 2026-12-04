using System.Runtime.InteropServices;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

/// <summary>Each table call makes Windows build the table, so a steady tick must read straight into last tick's buffer.</summary>
[TestFixture]
public sealed class NetworkTableReuseTests
{
    [Test]
    public void AReusedBufferIsReadOnceWithoutASizeProbe()
    {
        var buffer = new byte[64];
        var original = buffer;
        var calls = 0;
        var result = WindowsConnections.ReadInto(ref buffer, (IntPtr pointer, ref int size) =>
        {
            calls++;
            Assert.That(pointer, Is.Not.EqualTo(IntPtr.Zero));
            Assert.That(size, Is.EqualTo(64));
            Marshal.Copy(new byte[] { 1, 2, 3, 4, 5, 6 }, 0, pointer, 6);
            size = 6;
            return 0;
        });
        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(result.Success, Is.True);
            Assert.That(result.Table.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
            Assert.That(buffer, Is.SameAs(original));
        });
    }

    [Test]
    public void AFirstReadProbesAndKeepsRoomToGrow()
    {
        byte[]? buffer = null;
        var calls = 0;
        var result = WindowsConnections.ReadInto(ref buffer, (IntPtr pointer, ref int size) =>
        {
            if (++calls == 1)
            {
                size = 8;
                return 122;
            }

            Marshal.Copy(new byte[] { 9, 9, 9, 9, 9, 9, 9, 9 }, 0, pointer, 8);
            return 0;
        });
        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.EqualTo(2));
            Assert.That(result.Table.ToArray(), Is.EqualTo(Enumerable.Repeat((byte)9, 8).ToArray()));
            Assert.That(buffer, Has.Length.GreaterThan(8));
        });
    }

    [Test]
    public void AGrownTableFallsBackToTheProbeAndReplacesTheBuffer()
    {
        var buffer = new byte[8];
        var calls = 0;
        var result = WindowsConnections.ReadInto(ref buffer, (IntPtr pointer, ref int size) =>
        {
            calls++;
            if (calls == 1)
            {
                Assert.That(size, Is.EqualTo(8));
                size = 32;
                return 122;
            }

            if (calls == 2)
            {
                Assert.That(pointer, Is.EqualTo(IntPtr.Zero));
                size = 32;
                return 122;
            }

            Assert.That(size, Is.EqualTo(32));
            Marshal.Copy(new byte[32], 0, pointer, 32);
            return 0;
        });
        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.EqualTo(3));
            Assert.That(result.Success, Is.True);
            Assert.That(result.Length, Is.EqualTo(32));
            Assert.That(buffer, Has.Length.GreaterThan(32));
        });
    }

    [TestCase(5u)]
    [TestCase(234u)]
    public void AReusedReadFailureKeepsItsCodeWithoutRetrying(uint code)
    {
        var buffer = new byte[16];
        var calls = 0;
        var result = WindowsConnections.ReadInto(ref buffer, (IntPtr _, ref int _) =>
        {
            calls++;
            return code;
        });
        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(result.Success, Is.False);
            Assert.That(result.ErrorCode, Is.EqualTo(unchecked((int)code)));
        });
    }

    [TestCase(3)]
    [TestCase(17)]
    public void AReusedSuccessWithAnImpossibleLengthIsInvalidData(int supplied)
    {
        var buffer = new byte[16];
        var result = WindowsConnections.ReadInto(ref buffer, (IntPtr _, ref int size) =>
        {
            size = supplied;
            return 0;
        });
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.ErrorCode, Is.EqualTo(13));
        });
    }
}