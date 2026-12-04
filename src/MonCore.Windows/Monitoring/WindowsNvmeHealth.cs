using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MonCore.Windows.Monitoring;

/// <summary>Read two counters from the NVMe health log for fixed, single-disk volumes.</summary>
internal static partial class WindowsNvmeHealth
{
    private const int ProtocolHeaderBytes = 40;
    private const int DescriptorBytes = 8 + ProtocolHeaderBytes;
    private const int HealthLogBytes = 512;
    private const uint ProtocolTypeNvme = 3;
    private const uint LogPage = 2;

    internal readonly record struct Volume(string Letter, string Id, uint DiskNumber);

    internal static IReadOnlyList<Volume> DiscoverVolumes(CancellationToken token)
    {
        return DiscoverVolumes(DriveInfo.GetDrives(), static drive => drive.DriveType, static drive => drive.Name,
            VolumeName, WindowsDiskTemperature.DiskNumberFromPath, token);
    }

    internal static IReadOnlyList<Volume> DiscoverVolumes<T>(IReadOnlyList<T> drives, Func<T, DriveType> driveType,
        Func<T, string> driveName, Func<string, string?> volumeName, Func<string, uint?> diskNumber,
        CancellationToken token)
    {
        var volumes = new List<Volume>();
        for (var index = 0; index < drives.Count; index++)
        {
            var drive = drives[index];
            token.ThrowIfCancellationRequested();
            if (driveType(drive) != DriveType.Fixed || driveName(drive) is not { Length: 3 } root ||
                volumeName(root) is not { } id)
                continue;

            // Open the identified volume directly. Its letter may be reassigned during discovery.
            if (diskNumber(id[..^1]) is { } number)
                volumes.Add(new(root[..2], id, number));
        }

        return volumes;
    }

    private static unsafe string? VolumeName(string root)
    {
        const int capacity = 50; // One volume GUID path, its trailing slash and null terminator.
        var path = stackalloc char[capacity];
        return GetVolumeNameForVolumeMountPointW(root, path, capacity) == 0 ? null : new string(path);
    }

    internal static IReadOnlyList<HardwareSensorReading> ReadVolumes(IReadOnlyList<Volume> volumes,
        CancellationToken token)
    {
        return ReadVolumes(volumes, token, Read);
    }

    internal static IReadOnlyList<HardwareSensorReading> ReadVolumes(IReadOnlyList<Volume> volumes,
        CancellationToken token,
        Func<uint, (byte Endurance, byte? Spare, long ReadAt)?> read)
    {
        var disks = new Dictionary<uint, (byte Endurance, byte? Spare, long ReadAt)?>();
        var readings = new List<HardwareSensorReading>();
        foreach (var volume in volumes)
        {
            token.ThrowIfCancellationRequested();
            var number = volume.DiskNumber;
            if (!disks.TryGetValue(number, out var health))
                disks[number] = health = read(number);
            if (health is not { } data) continue;
            readings.Add(new(HardwareSensorKind.NvmeEnduranceUsed, volume.Letter, null, data.Endurance, data.ReadAt));
            if (data.Spare is { } spare)
                readings.Add(new(HardwareSensorKind.NvmeAvailableSpare, volume.Letter, null, spare, data.ReadAt));
        }

        return readings;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int GetVolumeNameForVolumeMountPointW(string mountPoint, char* volumeName,
        uint capacity);

    internal delegate bool StorageQuery(SafeFileHandle disk, byte[] request, byte[] data, out int count);

    private static (byte Endurance, byte? Spare, long ReadAt)? Read(uint diskNumber)
    {
        return Read(diskNumber, WindowsDiskTemperature.Open, WindowsDiskTemperature.QueryStorageProperty,
            Stopwatch.GetTimestamp);
    }

    internal static (byte Endurance, byte? Spare, long ReadAt)? Read(uint diskNumber,
        Func<string, uint, SafeFileHandle> open, StorageQuery query, Func<long> timestamp)
    {
        const uint genericRead = 0x80000000;
        const uint storageDeviceProtocolSpecificProperty = 50;
        const uint nvmeHealthLogPage = 0x02;
        using var disk = open(FormattableString.Invariant($"PhysicalDrive{diskNumber}"), genericRead);
        if (disk.IsInvalid) return null;

        var request = new byte[DescriptorBytes + HealthLogBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(request, storageDeviceProtocolSpecificProperty);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8), ProtocolTypeNvme);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(12), LogPage);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(16), nvmeHealthLogPage);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(24), ProtocolHeaderBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(28), HealthLogBytes);
        var data = new byte[request.Length];
        if (!query(disk, request, data, out var count) ||
            count < DescriptorBytes || count > data.Length ||
            Parse(data.AsSpan(0, count)) is not { } health)
            return null;

        return (health.Endurance, health.Spare, timestamp());
    }

    internal static (byte Endurance, byte? Spare)? Parse(ReadOnlySpan<byte> descriptor)
    {
        if (descriptor.Length < DescriptorBytes + HealthLogBytes ||
            BinaryPrimitives.ReadUInt32LittleEndian(descriptor) != DescriptorBytes ||
            BinaryPrimitives.ReadUInt32LittleEndian(descriptor[4..]) != DescriptorBytes ||
            BinaryPrimitives.ReadUInt32LittleEndian(descriptor[8..]) != ProtocolTypeNvme ||
            BinaryPrimitives.ReadUInt32LittleEndian(descriptor[12..]) != LogPage)
            return null;

        var offset = BinaryPrimitives.ReadUInt32LittleEndian(descriptor[24..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(descriptor[28..]);
        if (offset < ProtocolHeaderBytes || offset > descriptor.Length - 8 ||
            size < HealthLogBytes || size > descriptor.Length - 8 - offset)
            return null;

        var log = descriptor.Slice(8 + (int)offset, HealthLogBytes);
        if (log.IndexOfAnyExcept((byte)0) < 0) return null;
        return (log[5], log[3] <= 100 ? log[3] : null);
    }
}