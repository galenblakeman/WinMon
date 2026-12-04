using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class WindowsNvmeHealthTests
{
    [Test]
    public void DiscoverVolumes_UsesFixedRootsAndMapsVolumeIdentityBeforeDiskNumber()
    {
        (DriveType Type, string Root)[] drives =
        [
            (DriveType.Removable, "A:\\"), (DriveType.Fixed, "bad-root"), (DriveType.Fixed, "C:\\"),
            (DriveType.Fixed, "D:\\"), (DriveType.Fixed, "E:\\")
        ];
        var calls = new List<string>();
        var volumes = WindowsNvmeHealth.DiscoverVolumes(drives,
            drive =>
            {
                calls.Add("type " + drive.Root);
                return drive.Type;
            },
            drive =>
            {
                calls.Add("name " + drive.Root);
                return drive.Root;
            },
            root =>
            {
                calls.Add("volume " + root);
                return root == "D:\\" ? null : "volume-" + root[0] + "\\";
            },
            path =>
            {
                calls.Add("disk " + path);
                return path == "volume-C" ? 4u : null;
            }, CancellationToken.None);

        Assert.That(volumes, Is.EqualTo(new[] { new WindowsNvmeHealth.Volume("C:", "volume-C\\", 4) }));
        Assert.That(calls, Is.EqualTo(new[]
        {
            "type A:\\", "type bad-root", "name bad-root", "type C:\\", "name C:\\", "volume C:\\", "disk volume-C",
            "type D:\\", "name D:\\", "volume D:\\", "type E:\\", "name E:\\", "volume E:\\", "disk volume-E"
        }));
    }

    [Test]
    public void DiscoverVolumes_CancellationStopsBeforeInspectingTheNextDrive()
    {
        using var cancellation = new CancellationTokenSource();
        var seen = new List<string>();
        Assert.Throws<OperationCanceledException>(() => WindowsNvmeHealth.DiscoverVolumes(new[] { "C:\\", "D:\\" },
            root =>
            {
                seen.Add(root);
                cancellation.Cancel();
                return DriveType.Removable;
            }, root => root,
            _ => throw new AssertionException("Unexpected volume lookup"),
            _ => throw new AssertionException("Unexpected disk lookup"),
            cancellation.Token));
        Assert.That(seen, Is.EqualTo(new[] { "C:\\" }));
    }

    [Test]
    [Category("Integration")]
    public void DiscoverVolumes_DefaultBoundaryReturnsValidVolumeIdentifiers()
    {
        var volumes = WindowsNvmeHealth.DiscoverVolumes(CancellationToken.None);
        Assert.That(volumes.All(volume => volume.Letter.Length == 2 && volume.Id.EndsWith('\\')), Is.True);
    }

    [Test]
    public void Read_BuildsTheHealthRequestAndDisposesTheDisk()
    {
        SafeFileHandle? disk = null;

        SafeFileHandle Open(string name, uint access)
        {
            Assert.That(name, Is.EqualTo("PhysicalDrive9"));
            Assert.That(access, Is.EqualTo(0x80000000u));
            return disk = new SafeFileHandle(new IntPtr(123), false);
        }

        bool Query(SafeFileHandle handle, byte[] request, byte[] output, out int count)
        {
            Assert.That(handle, Is.SameAs(disk));
            Assert.That(request.Length, Is.EqualTo(560));
            Assert.That(
                new[] { 0, 8, 12, 16, 24, 28 }.Select(offset =>
                    BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(offset))),
                Is.EqualTo(new uint[] { 50, 3, 2, 2, 40, 512 }));
            Descriptor(12, 85).CopyTo(output, 0);
            count = output.Length;
            return true;
        }

        Assert.That(WindowsNvmeHealth.Read(9, Open, Query, () => 123), Is.EqualTo(((byte)12, (byte?)85, 123L)));
        Assert.That(disk!.IsClosed, Is.True);
    }

    [TestCase(false, 560)]
    [TestCase(true, 47)]
    [TestCase(true, 561)]
    [TestCase(true, 48)]
    public void Read_RejectsFailedOrMalformedResponsesAndDisposesTheDisk(bool success, int length)
    {
        var disk = new SafeFileHandle(new IntPtr(123), false);

        bool Query(SafeFileHandle handle, byte[] request, byte[] output, out int count)
        {
            count = length;
            return success;
        }

        Assert.That(
            WindowsNvmeHealth.Read(1, (_, _) => disk, Query,
                () => throw new AssertionException("Unexpected timestamp")), Is.Null);
        Assert.That(disk.IsClosed, Is.True);
    }

    [Test]
    public void Read_RejectsInvalidDiskWithoutQuerying()
    {
        var disk = new SafeFileHandle(IntPtr.Zero, false);

        bool Query(SafeFileHandle handle, byte[] request, byte[] output, out int count)
        {
            throw new AssertionException("Unexpected query");
        }

        Assert.That(
            WindowsNvmeHealth.Read(1, (_, _) => disk, Query,
                () => throw new AssertionException("Unexpected timestamp")), Is.Null);
        Assert.That(disk.IsClosed, Is.True);
    }

    [Test]
    [Category("Integration")]
    public void ReadVolumes_DefaultBoundaryRejectsAnUnavailablePhysicalDisk()
    {
        WindowsNvmeHealth.Volume[] volumes = [new("Z:", "unavailable", uint.MaxValue)];
        Assert.That(WindowsNvmeHealth.ReadVolumes(volumes, CancellationToken.None), Is.Empty);
    }

    [Test]
    public void ReadVolumes_ReusesEachDiskResultAndPreservesVolumeReadings()
    {
        WindowsNvmeHealth.Volume[] volumes =
        [
            new("C:", "volume-c", 1), new("D:", "volume-d", 1),
            new("E:", "volume-e", 2), new("F:", "volume-f", 3), new("G:", "volume-g", 3)
        ];
        var reads = new List<uint>();
        var readings = WindowsNvmeHealth.ReadVolumes(volumes, CancellationToken.None, number =>
        {
            reads.Add(number);
            return number switch { 1 => (12, (byte?)85, 123), 2 => (7, (byte?)null, 456), _ => null };
        });
        Assert.Multiple(() =>
        {
            Assert.That(reads, Is.EqualTo(new uint[] { 1, 2, 3 }));
            Assert.That(readings.Select(item => (item.Kind, item.Target, item.Value, item.LastReadAt)), Is.EqualTo(new[]
            {
                (HardwareSensorKind.NvmeEnduranceUsed, "C:", 12d, 123L),
                (HardwareSensorKind.NvmeAvailableSpare, "C:", 85d, 123L),
                (HardwareSensorKind.NvmeEnduranceUsed, "D:", 12d, 123L),
                (HardwareSensorKind.NvmeAvailableSpare, "D:", 85d, 123L),
                (HardwareSensorKind.NvmeEnduranceUsed, "E:", 7d, 456L)
            }));
            Assert.That(WindowsNvmeHealth.ReadVolumes([], CancellationToken.None), Is.Empty);
        });
    }

    [Test]
    public void ReadVolumes_CancellationStopsBeforeTheNextDisk()
    {
        using var cancellation = new CancellationTokenSource();
        WindowsNvmeHealth.Volume[] volumes = [new("C:", "volume-c", 1), new("D:", "volume-d", 2)];
        var reads = new List<uint>();
        Assert.Throws<OperationCanceledException>(() => WindowsNvmeHealth.ReadVolumes(volumes, cancellation.Token,
            number =>
            {
                reads.Add(number);
                cancellation.Cancel();
                return (1, (byte?)null, 10);
            }));
        Assert.That(reads, Is.EqualTo(new uint[] { 1 }));
    }

    [TestCase(0, 100)]
    [TestCase(112, 0)]
    [TestCase(255, 92)]
    public void Parse_PreservesZeroAndAboveRatedEndurance(byte used, byte spare)
    {
        Assert.That(WindowsNvmeHealth.Parse(Descriptor(used, spare)), Is.EqualTo((used, (byte?)spare)));
    }

    [Test]
    public void Parse_RejectsTruncationBadOffsetsAndAnUnpopulatedLog()
    {
        var invalidOffset = Descriptor(4, 100);
        BinaryPrimitives.WriteUInt32LittleEndian(invalidOffset.AsSpan(24), uint.MaxValue);
        var invalidSpare = Descriptor(4, 101);
        var emptyLog = Descriptor(0, 0);
        Array.Clear(emptyLog, 48, 512);
        Assert.Multiple(() =>
        {
            Assert.That(WindowsNvmeHealth.Parse(invalidOffset), Is.Null);
            Assert.That(WindowsNvmeHealth.Parse(emptyLog), Is.Null);
            Assert.That(WindowsNvmeHealth.Parse(Descriptor(4, 100).AsSpan(0, 559)), Is.Null);
            Assert.That(WindowsNvmeHealth.Parse(invalidSpare), Is.EqualTo(((byte)4, (byte?)null)));
        });
    }

    private static byte[] Descriptor(byte used, byte spare)
    {
        var data = new byte[560];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 48);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 48);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 40);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), 512);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(49), 303);
        data[51] = spare;
        data[53] = used;
        return data;
    }
}