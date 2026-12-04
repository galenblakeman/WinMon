using System.Runtime.InteropServices;

namespace WinMon.NetworkProbe;

internal static partial class TraceSessionStatistics
{
    private const uint Query = 0;
    private const uint Stop = 1;
    private const uint TracedGuid = 0x00020000;
    private const int NameLength = 1024;

    internal static TraceLoss Read(string name)
    {
        return Control(name, Query);
    }

    internal static TraceLoss StopAndRead(string name)
    {
        return Control(name, Stop);
    }

    private static unsafe TraceLoss Control(string name, uint operation)
    {
        // ControlTrace writes both the properties and the trailing UTF-16 names.
        PropertiesBuffer buffer = default;
        buffer.Properties.Wnode.BufferSize = (uint)sizeof(PropertiesBuffer);
        buffer.Properties.Wnode.Flags = TracedGuid;
        buffer.Properties.LoggerNameOffset = (uint)sizeof(TraceProperties);
        buffer.Properties.LogFileNameOffset = buffer.Properties.LoggerNameOffset + NameLength * sizeof(char);
        var result = ControlTrace(0, name, &buffer.Properties, operation);
        if (result != 0)
            Marshal.ThrowExceptionForHR(unchecked((int)(0x80070000u | (result & 0xffff))));
        return new TraceLoss(buffer.Properties.EventsLost, buffer.Properties.RealTimeBuffersLost);
    }

    [LibraryImport("advapi32.dll", EntryPoint = "ControlTraceW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint ControlTrace(ulong traceId, string name, TraceProperties* properties,
        uint operation);

    [StructLayout(LayoutKind.Sequential)]
    private struct WnodeHeader
    {
        internal uint BufferSize;
        internal uint ProviderId;
        internal ulong HistoricalContext;
        internal long TimeStamp;
        internal Guid Guid;
        internal uint ClientContext;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceProperties
    {
        internal WnodeHeader Wnode;
        internal uint BufferSize;
        internal uint MinimumBuffers;
        internal uint MaximumBuffers;
        internal uint MaximumFileSize;
        internal uint LogFileMode;
        internal uint FlushTimer;
        internal uint EnableFlags;
        internal int AgeLimit;
        internal uint NumberOfBuffers;
        internal uint FreeBuffers;
        internal uint EventsLost;
        internal uint BuffersWritten;
        internal uint LogBuffersLost;
        internal uint RealTimeBuffersLost;
        internal nint LoggerThreadId;
        internal uint LogFileNameOffset;
        internal uint LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct PropertiesBuffer
    {
        internal TraceProperties Properties;
        internal fixed char Names[2 * NameLength];
    }
}

internal readonly record struct TraceLoss(long EventsLost, long RealTimeBuffersLost);