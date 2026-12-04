using System.ComponentModel;
using System.Runtime.InteropServices;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class GpuCounterArrayTests
{
    private const uint MoreData = 0x800007D2;

    [Test]
    public void ReadCounters_ReusesBufferAndRetriesWhenItGrows()
    {
        var name = Marshal.StringToHGlobalUni("pid_1");
        try
        {
            var calls = 0;
            var grow = false;

            uint Read(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr buffer)
            {
                calls++;
                Assert.That(format, Is.EqualTo(0x8200u));
                count = 1;
                if (buffer == IntPtr.Zero)
                {
                    bytes = 24;
                    return MoreData;
                }

                if (grow)
                {
                    grow = false;
                    return MoreData;
                }

                bytes = 24;
                Marshal.StructureToPtr(new Item { Name = name, Value = new Value { Data = 37 } }, buffer, false);
                return 0;
            }

            using var buffer = new WindowsGpuSampler.CounterBuffer();
            var first = WindowsGpuSampler.ReadCounters(new IntPtr(1), null, buffer, Read);
            Assert.That(first.Single().Value, Is.EqualTo(37));
            Assert.That(calls, Is.EqualTo(2));
            var second = WindowsGpuSampler.ReadCounters(new IntPtr(1), null, buffer, Read);
            Assert.That(second.Single().Name, Is.EqualTo("pid_1"));
            Assert.That(calls, Is.EqualTo(3));
            grow = true;
            Assert.That(WindowsGpuSampler.ReadCounters(new IntPtr(1), null, buffer, Read).Single().Value,
                Is.EqualTo(37));
            Assert.That(calls, Is.EqualTo(6));
        }
        finally
        {
            Marshal.FreeHGlobal(name);
        }
    }

    [Test]
    public void ReadCounters_HandlesEmptyInvalidAndChangingArrays()
    {
        uint Empty(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr buffer)
        {
            bytes = count = 0;
            return 0;
        }

        Assert.That(WindowsGpuSampler.ReadCounters(IntPtr.Zero, null, null, Empty), Is.Empty);

        uint Invalid(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr buffer)
        {
            bytes = 0;
            count = 0;
            return MoreData;
        }

        Assert.Throws<Win32Exception>(() => WindowsGpuSampler.ReadCounters(IntPtr.Zero, null, null, Invalid));

        var calls = 0;

        uint Changing(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr buffer)
        {
            calls++;
            bytes = 24;
            count = 0;
            return MoreData;
        }

        Assert.Throws<Win32Exception>(() => WindowsGpuSampler.ReadCounters(IntPtr.Zero, null, null, Changing));
        Assert.That(calls, Is.EqualTo(6));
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