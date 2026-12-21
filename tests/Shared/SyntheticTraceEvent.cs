using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;

namespace WinMon.Tests;

// TraceEvent 3.2.8 has no public event-header factory. This owns only synthetic memory: no ETW source constructor
// runs and no native session exists.
internal sealed class SyntheticTraceEvent : IDisposable
{
    /// <summary>UTC time of trace QPC 1000, the session start; one QPC tick is one millisecond.</summary>
    internal static readonly DateTime SessionStartUtc = new(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);

    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo RecordField = typeof(TraceEvent).GetField("eventRecord", Fields)!;
    private static readonly FieldInfo UserDataField = typeof(TraceEvent).GetField("userData", Fields)!;
    private nint _record, _payload;

    internal SyntheticTraceEvent(byte version = 1, int pid = 42, long timestamp = 3000, bool clock = true,
        byte[]? payload = null)
    {
        // TraceEvent resolves raw PID -1 through thread metadata that these synthetic headers do not contain.
        if (pid == -1) throw new ArgumentOutOfRangeException(nameof(pid));
        var type = RecordField.FieldType.GetElementType()!;
        var record = Activator.CreateInstance(type)!;
        var headerField = type.GetField("EventHeader")!;
        var header = Activator.CreateInstance(headerField.FieldType)!;
        headerField.FieldType.GetField("Version")!.SetValue(header, version);
        headerField.FieldType.GetField("ProcessId")!.SetValue(header, pid);
        headerField.FieldType.GetField("TimeStamp")!.SetValue(header, timestamp);
        headerField.SetValue(record, header);
        Data = (TraceEvent)RuntimeHelpers.GetUninitializedObject(typeof(TcpIpTraceData));
        if (clock)
        {
            var source = (ETWTraceEventSource)RuntimeHelpers.GetUninitializedObject(typeof(ETWTraceEventSource));
            // No constructor ran and no native resources exist; do not run the native source finalizer.
            GC.SuppressFinalize(source);
            typeof(TraceEventSource).GetField("_QPCFreq", Fields)!.SetValue(source, 1000L);
            typeof(TraceEventSource).GetField("_syncTimeQPC", Fields)!.SetValue(source, 1000L);
            typeof(TraceEventSource).GetField("_syncTimeUTC", Fields)!.SetValue(source, SessionStartUtc);
            typeof(TraceEventSource).GetField("sessionStartTimeQPC", Fields)!.SetValue(source, 1000L);
            typeof(TraceEvent).GetField("traceEventSource", Fields)!.SetValue(Data, source);
        }

        try
        {
            if (payload is not null)
            {
                _payload = Marshal.AllocHGlobal(Math.Max(1, payload.Length));
                Marshal.Copy(payload, 0, _payload, payload.Length);
                type.GetField("UserDataLength")!.SetValue(record, checked((ushort)payload.Length));
                type.GetField("UserData")!.SetValue(record, _payload);
                UserDataField.SetValue(Data, _payload);
            }

            _record = Marshal.AllocHGlobal(Marshal.SizeOf(type));
            Marshal.StructureToPtr(record, _record, false);
            RecordField.SetValue(Data, _record);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal TraceEvent Data { get; }

    public void Dispose()
    {
        RecordField.SetValue(Data, nint.Zero);
        UserDataField.SetValue(Data, nint.Zero);
        if (_record != 0) Marshal.FreeHGlobal(_record);
        if (_payload != 0) Marshal.FreeHGlobal(_payload);
        _record = _payload = 0;
    }
}
