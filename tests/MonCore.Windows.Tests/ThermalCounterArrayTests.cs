using System.Runtime.InteropServices;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class ThermalCounterArrayTests
{
    private const uint MoreData = 0x800007D2;

    [Test]
    public void ReadZones_DefaultBoundarySkipsAnUnavailableCounter()
    {
        Assert.That(MemoryPressureCounter.NativeMemoryPressurePdh.ReadZones(IntPtr.Zero, true), Is.Empty);
    }

    [Test]
    public void ReadZones_DecodesValidValuesAndPreservesPrecision()
    {
        var firstName = Marshal.StringToHGlobalUni("zone one");
        var secondName = Marshal.StringToHGlobalUni("zone two");
        try
        {
            uint Read(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr buffer)
            {
                Assert.That(counter, Is.EqualTo(new IntPtr(1)));
                Assert.That(format, Is.EqualTo(0x200u));
                count = 3;
                var stride = Marshal.SizeOf<Item>();
                bytes = (uint)(3 * stride);
                if (buffer == IntPtr.Zero) return MoreData;
                Marshal.StructureToPtr(new Item { Name = firstName, Value = new Value { Status = 0, Data = 3000 } },
                    buffer, false);
                Marshal.StructureToPtr(new Item { Name = secondName, Value = new Value { Status = 1, Data = 3010 } },
                    IntPtr.Add(buffer, stride), false);
                Marshal.StructureToPtr(
                    new Item { Name = firstName, Value = new Value { Status = 0, Data = double.NaN } },
                    IntPtr.Add(buffer, stride * 2), false);
                return 0;
            }

            var zones = MemoryPressureCounter.NativeMemoryPressurePdh.ReadZones(new IntPtr(1), true, Read);
            Assert.That(zones,
                Is.EqualTo(new[]
                    { new ThermalZoneRaw("zone one", 3000, true), new ThermalZoneRaw("zone two", 3010, true) }));
        }
        finally
        {
            Marshal.FreeHGlobal(firstName);
            Marshal.FreeHGlobal(secondName);
        }
    }

    [TestCase(0u, 0u)]
    [TestCase(1u, 100u)]
    [TestCase(MoreData, 0u)]
    [TestCase(MoreData, 1048577u)]
    public void ReadZones_RejectsInvalidSizing(uint status, uint requestedBytes)
    {
        var calls = 0;

        uint Read(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr buffer)
        {
            calls++;
            bytes = requestedBytes;
            count = 0;
            return status;
        }

        Assert.That(MemoryPressureCounter.NativeMemoryPressurePdh.ReadZones(new IntPtr(1), false, Read), Is.Empty);
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(MemoryPressureCounter.NativeMemoryPressurePdh.ReadZones(IntPtr.Zero, false, Read), Is.Empty);
        Assert.That(calls, Is.EqualTo(1));
    }

    [TestCase(1u, 1u, 24u)]
    [TestCase(0u, 4097u, 24u)]
    [TestCase(0u, 2u, 24u)]
    public void ReadZones_RejectsInvalidResult(uint resultStatus, uint resultCount, uint returnedBytes)
    {
        var calls = 0;

        uint Read(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr buffer)
        {
            calls++;
            bytes = buffer == IntPtr.Zero ? 24u : returnedBytes;
            count = buffer == IntPtr.Zero ? 0 : resultCount;
            return buffer == IntPtr.Zero ? MoreData : resultStatus;
        }

        Assert.That(MemoryPressureCounter.NativeMemoryPressurePdh.ReadZones(new IntPtr(1), false, Read), Is.Empty);
        Assert.That(calls, Is.EqualTo(2));
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Value
    {
        [FieldOffset(0)] public uint Status;
        [FieldOffset(8)] public double Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Item
    {
        public IntPtr Name;
        public Value Value;
    }
}