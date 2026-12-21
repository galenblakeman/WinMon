using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MonCore.Monitoring;

// ReSharper disable StringLiteralTypo

namespace MonCore.Windows.Monitoring;

/// <summary>Report the busiest physical GPU engine across all adapters, without vendor dependencies.</summary>
internal sealed class WindowsGpuSampler : IDisposable
{
    private SafeQuery? _query;
    private IntPtr _counter;
    private CounterBuffer? _engineBuffer;
    private readonly WindowsGpuMemory _memory = new();
    private readonly WindowsGpuThermals _thermals;
    private readonly Func<uint> _collectEngineData;
    private readonly Func<EngineCounter[]>? _readStressCounters;
    private readonly Func<WindowsGpuDevice[]> _discoverDevices;
    private long _timestamp;

    private long _collectionFileTime;

    // About 600 instance names repeat every second. Each is parsed once and reused while the instance exists.
    private Dictionary<string, EngineInstance?> _instances = new(StringComparer.Ordinal);
    private Dictionary<string, EngineInstance?> _nextInstances = new(StringComparer.Ordinal);
    private readonly List<EngineReading> _readings = [];
    private readonly EngineAggregation _aggregation = new();
    private static readonly SearchValues<char> DecimalDigits = SearchValues.Create("0123456789");
    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdefABCDEF");
    private static readonly int ValueOffset = (int)Marshal.OffsetOf<CounterItem>(nameof(CounterItem.Value));

    private WindowsGpuDevice[] _devices = [];
    private long _devicesRead;
    private string? _deviceId;

    internal WindowsGpuSampler(WindowsGpuThermals? thermals = null, Func<uint>? collectEngineData = null,
        Func<EngineCounter[]>? readStressCounters = null, Func<WindowsGpuDevice[]>? discoverDevices = null)
    {
        _thermals = thermals ?? new();
        _collectEngineData = collectEngineData ?? CollectEngineData;
        _readStressCounters = readStressCounters;
        _discoverDevices = discoverDevices ?? WindowsGpuDevices.Discover;
    }

    private void RefreshDevices(string? deviceId)
    {
        var now = Stopwatch.GetTimestamp();
        if (_devicesRead == 0 || _deviceId != deviceId || now - _devicesRead > 30 * Stopwatch.Frequency)
        {
            _devices = _discoverDevices();
            _devicesRead = now;
            _deviceId = deviceId;
        }
    }

    public MonitorSample Sample(MonitorSample sample, bool reset, string? deviceId = null,
        bool includeGpuDeviceIdentity = false, bool trendsOnly = false)
    {
        if (reset) Reset();
        if (!trendsOnly)
            sample = sample with { Resources = sample.Resources with { GpuThermals = _thermals.Read() } };
        try
        {
            Check(_collectEngineData());
            var intervalStart = _collectionFileTime;
            _collectionFileTime = DateTime.UtcNow.ToFileTimeUtc();
            var now = Stopwatch.GetTimestamp();
            var seconds = (now - _timestamp) / (double)Stopwatch.Frequency;
            var validInterval = _timestamp != 0 && seconds is > 0 and <= 5;
            _timestamp = now;
            // Formatting a rate before its second collection can fail. Keep the query
            // alive so that failure cannot turn every pass into another first sample.
            if (!validInterval) return sample;
            var counters = _readStressCounters is null
                ? ReadCounters(_counter, _instances, _engineBuffer ??= new())
                : new ArraySegment<EngineCounter>(_readStressCounters());
            var readings = Parse(counters, _instances, _nextInstances, _readings);
            (_instances, _nextInstances) = (_nextInstances, _instances);
            if (deviceId is not null || includeGpuDeviceIdentity) RefreshDevices(deviceId);
            var device = deviceId is null
                ? null
                : _devices.FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, deviceId, StringComparison.OrdinalIgnoreCase));
            var busiest = deviceId is not null && device is null
                ? null
                : _aggregation.Busiest(readings, device?.Adapter);
            if (trendsOnly) return AttachTrendResources(sample, busiest, device);
            var perProcess = _aggregation.ByProcess(readings);
            return sample with
            {
                Resources = AttachGpuResources(sample.Resources, busiest, device, includeGpuDeviceIdentity),
                Processes = AttachProcesses(sample.Processes, perProcess, intervalStart, ReadCreationTime)
            };
        }
        catch (Win32Exception ex)
        {
            Trace.TraceWarning("GPU counters unavailable: {0}", ex.Message);
            ResetEngineQuery();
            return sample;
        }
    }

    private MonitorSample AttachTrendResources(MonitorSample sample, GpuUsage? busiest, WindowsGpuDevice? device)
    {
        if (busiest is null) return sample;
        var adapter = device ?? WindowsGpuDevices.FindByAdapter(_devices, busiest.Adapter);
        return sample with
        {
            Resources = sample.Resources with
            {
                GpuPercent = busiest.Percent,
                GpuId = busiest.Adapter,
                GpuName = adapter?.Name ?? ""
            }
        };
    }

    private ResourceSample AttachGpuResources(ResourceSample resources, GpuUsage? busiest, WindowsGpuDevice? device,
        bool includeGpuDeviceIdentity)
    {
        if (busiest is null)
            return includeGpuDeviceIdentity && device is not null
                ? resources with { GpuDeviceInstanceId = device.Id }
                : resources;
        return _memory.Attach(resources with
        {
            GpuPercent = busiest.Percent, GpuId = busiest.Adapter, GpuEngine = busiest.Engine,
            GpuDeviceInstanceId = device?.Id ?? (includeGpuDeviceIdentity
                ? WindowsGpuDevices.FindByAdapter(_devices, busiest.Adapter)?.Id
                : null),
            GpuGraphicsClockMhz = _aggregation.GraphicsNode(busiest.Adapter) is { } node
                ? _thermals.ReadGraphicsClock(busiest.Adapter, node)
                : null,
            GpuName = device?.Name ?? resources.GpuName
        });
    }

    internal (double? Percent, double? Temperature, double? WorkerPercent) ReadStressMetrics(string adapter,
        int? worker)
    {
        var temperature = _thermals.Read().FirstOrDefault(item => item.AdapterId == adapter)?.TemperatureCelsius;
        try
        {
            Check(_collectEngineData());
            var now = Stopwatch.GetTimestamp();
            var validInterval = _timestamp != 0 && Stopwatch.GetElapsedTime(_timestamp, now).TotalSeconds <= 5;
            _timestamp = now;
            if (!validInterval) return (null, temperature, null);
            var counters = _readStressCounters is null
                ? ReadCounters(_counter, _instances, _engineBuffer ??= new())
                : new ArraySegment<EngineCounter>(_readStressCounters());
            var readings = Parse(counters, _instances, _nextInstances, _readings);
            (_instances, _nextInstances) = (_nextInstances, _instances);
            readings.RemoveAll(reading => !string.Equals(reading.Instance.EngineType, "3D",
                StringComparison.OrdinalIgnoreCase));
            var percent = _aggregation.Busiest(readings, adapter)?.Percent;
            if (worker is null) return (percent, temperature, null);
            readings.RemoveAll(reading => reading.Instance.ProcessId != worker);
            return (percent, temperature, _aggregation.Busiest(readings, adapter)?.Percent);
        }
        catch (Win32Exception ex)
        {
            Trace.TraceWarning("Stress test GPU counters unavailable: {0}", ex.Message);
            ResetEngineQuery();
            return (null, temperature, null);
        }
    }

    private uint CollectEngineData()
    {
        if (_query is null)
        {
            var status = Native.PdhOpenQueryW(null, UIntPtr.Zero, out var opened);
            _query = opened;
            Check(status);
            Check(Native.PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", UIntPtr.Zero,
                out _counter));
        }

        return Native.PdhCollectQueryData(_query);
    }

    /// <summary>Busiest physical engine across all adapters, or null when no engine has a valid reading.</summary>
    public static GpuUsage? Aggregate(IEnumerable<EngineCounter> counters)
    {
        return new EngineAggregation().Busiest(Parse(counters));
    }

    /// <summary>Each process's busiest engine; null for a process whose engines have no valid reading.</summary>
    public static IReadOnlyDictionary<int, GpuUsage?> AggregateProcesses(IEnumerable<EngineCounter> counters)
    {
        return new EngineAggregation().ByProcess(Parse(counters));
    }

    /// <summary>Pair counter values with parsed instance names, dropping names that are not engine instances.</summary>
    /// <param name="counters">Values from one collection.</param>
    /// <param name="previous">Names parsed in the last pass, reused when they recur.</param>
    /// <param name="next">Cleared and filled with this pass's names.</param>
    /// <param name="into">Cleared and filled instead of a new list, when the caller is done with the last one.</param>
    public static List<EngineReading> Parse(IEnumerable<EngineCounter> counters,
        Dictionary<string, EngineInstance?>? previous = null, Dictionary<string, EngineInstance?>? next = null,
        List<EngineReading>? into = null)
    {
        next?.Clear();
        var readings = into ?? new List<EngineReading>(counters.TryGetNonEnumeratedCount(out var count) ? count : 0);
        readings.Clear();
        foreach (var counter in counters)
        {
            if (previous is null || !previous.TryGetValue(counter.Name, out var instance))
                instance = ParseInstance(counter.Name);
            next?[counter.Name] = instance;
            if (instance is null) continue;
            var valid = counter.Status is 0 or 1 && double.IsFinite(counter.Value) && counter.Value >= 0;
            readings.Add(new EngineReading(instance, counter.Value, valid));
        }

        return readings;
    }

    /// <summary>Parse <c>pid_N_luid_0xH_0xL_phys_N_eng_N_engtype_T</c>, ignoring case; null for any other name.</summary>
    public static EngineInstance? ParseInstance(string name)
    {
        var rest = name.AsSpan();
        if (!Literal(ref rest, "pid_") || !Run(ref rest, DecimalDigits, out var pid) ||
            !Literal(ref rest, "_luid_")) return null;
        var luidStart = name.Length - rest.Length;
        if (!Literal(ref rest, "0x") || !Run(ref rest, HexDigits, out _) || !Literal(ref rest, "_0x") ||
            !Run(ref rest, HexDigits, out _)) return null;
        var luid = name.AsSpan(luidStart, name.Length - rest.Length - luidStart);
        if (!EngineFields(ref rest, out var physical, out var engine)) return null;
        // The engine type runs to the end of the name: at least one character, no line breaks.
        if (rest.EndsWith('\n')) rest = rest[..^1];
        if (rest.IsEmpty || rest.Contains('\n')) return null;
        // An out-of-range PID still describes a physical engine, so it counts towards the busiest engine.
        int? processId = int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
        return new EngineInstance(processId, $"{luid.ToString().ToLowerInvariant()}/{physical}", engine.ToString(),
            rest.ToString());

        static bool EngineFields(ref ReadOnlySpan<char> text, out ReadOnlySpan<char> physical,
            out ReadOnlySpan<char> engine)
        {
            physical = default;
            engine = default;
            return Literal(ref text, "_phys_") && Run(ref text, DecimalDigits, out physical) &&
                   Literal(ref text, "_eng_") && Run(ref text, DecimalDigits, out engine) &&
                   Literal(ref text, "_engtype_");
        }

        static bool Literal(ref ReadOnlySpan<char> text, string literal)
        {
            if (!text.StartsWith(literal, StringComparison.OrdinalIgnoreCase)) return false;
            text = text[literal.Length..];
            return true;
        }

        static bool Run(ref ReadOnlySpan<char> text, SearchValues<char> allowed, out ReadOnlySpan<char> run)
        {
            var end = text.IndexOfAnyExcept(allowed);
            run = end < 0 ? text : text[..end];
            text = text[run.Length..];
            return !run.IsEmpty;
        }
    }

    // Instances describe process contributions. Sum within each physical engine first;
    // independent engines/adapters must never be added together.
    // Instance-owned scratch storage: sampling is sequential, and independent samplers never share it.
    // The result dictionaries and GpuUsage records remain independent snapshots.
    public sealed class EngineAggregation
    {
        private readonly Dictionary<(string Adapter, string Engine), EngineTotal> _physicalEngines = [];
        private readonly Dictionary<(int ProcessId, string Adapter, string Engine), EngineTotal> _processEngines = [];
        private readonly Dictionary<int, EngineTotal?> _busiestProcesses = [];

        public GpuUsage? Busiest(List<EngineReading> readings, string? adapter = null)
        {
            _physicalEngines.Clear();
            foreach (var reading in readings)
            {
                if (adapter is not null && reading.Instance.Adapter != adapter) continue;
                var key = (reading.Instance.Adapter, reading.Instance.Engine);
                _physicalEngines[key] =
                    (_physicalEngines.TryGetValue(key, out var total) ? total : EngineTotal.Start(reading.Instance))
                    .Add(reading);
            }

            EngineTotal? busiest = null;
            foreach (var total in _physicalEngines.Values)
                if (total.Valid && (busiest is not { } current || total.Precedes(current)))
                    busiest = total;
            return busiest?.ToUsage();
        }

        internal uint? GraphicsNode(string adapter)
        {
            EngineTotal? graphics = null;
            foreach (var total in _physicalEngines.Values)
                if (total.Adapter == adapter && total.EngineType.Equals("3D", StringComparison.OrdinalIgnoreCase) &&
                    (graphics is not { } current || total.Precedes(current)))
                    graphics = total;

            return graphics is { } engine &&
                   uint.TryParse(engine.Engine, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal)
                ? ordinal
                : null;
        }

        public Dictionary<int, GpuUsage?> ByProcess(List<EngineReading> readings)
        {
            _processEngines.Clear();
            foreach (var reading in readings)
            {
                if (reading.Instance.ProcessId is not { } processId) continue;
                var key = (processId, reading.Instance.Adapter, reading.Instance.Engine);
                _processEngines[key] =
                    (_processEngines.TryGetValue(key, out var total) ? total : EngineTotal.Start(reading.Instance))
                    .Add(reading);
            }

            _busiestProcesses.Clear();
            foreach (var (key, total) in _processEngines)
            {
                _busiestProcesses.TryGetValue(key.ProcessId, out var current);
                _busiestProcesses[key.ProcessId] =
                    total.Valid && (current is not { } best || total.Precedes(best)) ? total : current;
            }

            var result = new Dictionary<int, GpuUsage?>(_busiestProcesses.Count);
            foreach (var (processId, total) in _busiestProcesses) result[processId] = total?.ToUsage();
            return result;
        }
    }

    public static IReadOnlyList<ProcessUsage> AttachProcesses(IReadOnlyList<ProcessUsage> processes,
        IReadOnlyDictionary<int, GpuUsage?> readings, long intervalStart, Func<int, long?> creationTime)
    {
        return
        [
            .. processes.Select(process =>
            {
                // No engine instance is not proof of idle. Only attribute counters when this
                // process lifetime spans the baseline and still owns the PID after collection.
                var gpu = readings.GetValueOrDefault(process.ProcessId);
                if (gpu is null || process.CreationTicks > intervalStart ||
                    creationTime(process.ProcessId) != process.CreationTicks) return process;
                return process with { GpuPercent = gpu.Percent, GpuEngine = gpu.Engine, GpuId = gpu.Adapter };
            })
        ];
    }

    private static long? ReadCreationTime(int pid)
    {
        using var handle = Native.OpenProcess(0x1000, false, pid);
        return !handle.IsInvalid && Native.GetProcessTimes(handle, out var created, out _, out _, out _)
            ? created
            : null;
    }

    /// <param name="counter">The wildcard counter to read.</param>
    /// <param name="known">Names from the last pass; recurring instance names reuse those strings.</param>
    public static EngineCounter[] ReadCounters(IntPtr counter, Dictionary<string, EngineInstance?>? known = null)
    {
        return ReadCounters(counter, known, null).Array!;
    }

    private const uint CounterFormat = 0x200 | 0x8000;
    private const uint MoreData = 0x800007D2;
    private const uint InvalidArgument = 0xC0000BBD;

    internal delegate uint FormattedCounterReader(IntPtr counter, uint format, ref uint bytes, out uint count,
        IntPtr buffer);

    private static ArraySegment<EngineCounter> ReadCounters(IntPtr counter, Dictionary<string, EngineInstance?>? known,
        CounterBuffer? reusable)
    {
        return ReadCounters(counter, known, reusable, null);
    }

    internal static ArraySegment<EngineCounter> ReadCounters(IntPtr counter, Dictionary<string, EngineInstance?>? known,
        CounterBuffer? reusable, FormattedCounterReader? read)
    {
        if (reusable is { Capacity: > 0 } && TryReadCached(counter, known, reusable, read) is { } cached)
            return cached;

        // Instance counts can change between sizing and reading. Bound retries and allocation.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            uint bytes = 0;
            var status = read is null
                ? Native.PdhGetFormattedCounterArrayW(counter, CounterFormat, ref bytes, out _, IntPtr.Zero)
                : read(counter, CounterFormat, ref bytes, out _, IntPtr.Zero);
            if (status == 0 && bytes == 0) return DecodeCounters(IntPtr.Zero, 0, 0, known, reusable);
            if (status != MoreData) Check(status);
            if (bytes is 0 or > 16 * 1024 * 1024)
                throw new Win32Exception("GPU counter data exceeds the collection limit.");
            var buffer = ReserveCounterBuffer(reusable, bytes, out var allocated);
            bytes = allocated;
            try
            {
                uint count;
                status = read is null
                    ? Native.PdhGetFormattedCounterArrayW(counter, CounterFormat, ref bytes, out count, buffer)
                    : read(counter, CounterFormat, ref bytes, out count, buffer);
                if (status == MoreData) continue;
                Check(status);
                return DecodeCounters(buffer, Math.Min(bytes, allocated), count, known, reusable);
            }
            finally
            {
                if (reusable is null) Marshal.FreeHGlobal(buffer);
                GC.KeepAlive(reusable);
            }
        }

        throw new Win32Exception("GPU counter instances changed during collection.");
    }

    private static IntPtr ReserveCounterBuffer(CounterBuffer? reusable, uint bytes, out uint allocated)
    {
        if (reusable is null)
        {
            allocated = bytes;
            return Marshal.AllocHGlobal(checked((int)bytes));
        }

        var buffer = reusable.Reserve(bytes);
        allocated = reusable.Capacity;
        return buffer;
    }

    private static ArraySegment<EngineCounter>? TryReadCached(IntPtr counter,
        Dictionary<string, EngineInstance?>? known, CounterBuffer reusable, FormattedCounterReader? read)
    {
        var bytes = reusable.Capacity;
        var buffer = reusable.DangerousGetHandle();
        uint count;
        var status = read is null
            ? Native.PdhGetFormattedCounterArrayW(counter, CounterFormat, ref bytes, out count, buffer)
            : read(counter, CounterFormat, ref bytes, out count, buffer);
        if (status == 0)
        {
            var result = DecodeCounters(buffer, Math.Min(bytes, reusable.Capacity), count, known, reusable);
            GC.KeepAlive(reusable);
            return result;
        }

        // An undersized non-null buffer can return either status. Ask for the size with a null buffer.
        if (status is not (MoreData or InvalidArgument)) Check(status);
        return null;
    }

    private static ArraySegment<EngineCounter> DecodeCounters(IntPtr buffer, uint bytes, uint count,
        Dictionary<string, EngineInstance?>? known, CounterBuffer? reusable)
    {
        var stride = Marshal.SizeOf<CounterItem>();
        if ((ulong)count * (uint)stride > bytes) throw new Win32Exception("Invalid GPU counter array.");
        var itemCount = (int)count;
        var result = reusable?.GetItems(itemCount) ?? (itemCount == 0 ? [] : new EngineCounter[itemCount]);
        for (var i = 0; i < itemCount; i++)
        {
            // Read fields in place; PtrToStructure would box every item.
            var item = IntPtr.Add(buffer, i * stride);
            result[i] = new EngineCounter(InstanceName(Marshal.ReadIntPtr(item), known),
                BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, ValueOffset + 8)),
                unchecked((uint)Marshal.ReadInt32(item, ValueOffset)));
        }

        return new ArraySegment<EngineCounter>(result, 0, itemCount);
    }

    // The engine query and its buffer are owned by the sequential sampler.
    internal sealed class CounterBuffer() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        private EngineCounter[] _items = [];
        private int _itemCount;

        public uint Capacity { get; private set; }

        public EngineCounter[] GetItems(int count)
        {
            if (count > _items.Length) _items = new EngineCounter[count];
            if (count < _itemCount) Array.Clear(_items, count, _itemCount - count);
            _itemCount = count;
            return _items;
        }

        public IntPtr Reserve(uint bytes)
        {
            if (bytes <= Capacity) return handle;
            var next = Marshal.AllocHGlobal(checked((int)bytes));
            Marshal.FreeHGlobal(handle);
            SetHandle(next);
            Capacity = bytes;
            return next;
        }

        protected override bool ReleaseHandle()
        {
            Marshal.FreeHGlobal(handle);
            return true;
        }
    }

    // Instance names recur every second, one per process engine; copying each again was most of the sampler's allocation.
    internal static unsafe string InstanceName(IntPtr pointer, Dictionary<string, EngineInstance?>? known)
    {
        if (pointer == IntPtr.Zero) return "";
        var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((char*)pointer);
        return known is not null &&
               known.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out var existing, out _)
            ? existing
            : name.ToString();
    }

    private static void Check(uint status)
    {
        if (status != 0) throw new Win32Exception(unchecked((int)status));
    }

    public void Reset()
    {
        ResetEngineQuery();
        _memory.Dispose();
        _thermals.Reset();
    }

    private void ResetEngineQuery()
    {
        _query?.Dispose();
        _engineBuffer?.Dispose();
        _engineBuffer = null;
        _query = null;
        _counter = IntPtr.Zero;
        _timestamp = 0;
        _collectionFileTime = 0;
    }

    public void Dispose()
    {
        Reset();
    }

    public readonly record struct EngineCounter(string Name, double Value, uint Status = 0);

    public sealed record GpuUsage(string Adapter, string Engine, double Percent);

    /// <summary>A parsed engine instance name. Adapter is the lower-case LUID and physical index, such as <c>0x0_0x1234/0</c>.</summary>
    /// <param name="ProcessId">Owning process, or null when the PID does not fit an <see cref="int"/>.</param>
    public sealed record EngineInstance(int? ProcessId, string Adapter, string Engine, string EngineType);

    public readonly record struct EngineReading(EngineInstance Instance, double Value, bool Valid);

    /// <summary>One physical engine's summed contributions; any invalid contribution invalidates the engine.</summary>
    private readonly record struct EngineTotal(
        string Adapter,
        string Engine,
        string EngineType,
        double Total,
        bool Valid)
    {
        public static EngineTotal Start(EngineInstance instance)
        {
            return new EngineTotal(instance.Adapter, instance.Engine, instance.EngineType, 0, true);
        }

        public EngineTotal Add(EngineReading reading)
        {
            return this with { Total = Total + (reading.Valid ? reading.Value : 0), Valid = Valid && reading.Valid };
        }

        // Busiest first; ties fall to adapter, then engine, in ordinal order, so selection is stable.
        public bool Precedes(EngineTotal other)
        {
            if (Math.Abs(Total - other.Total) > 0.001) return Total > other.Total;
            var adapter = string.CompareOrdinal(Adapter, other.Adapter);
            return adapter != 0 ? adapter < 0 : string.CompareOrdinal(Engine, other.Engine) < 0;
        }

        public GpuUsage ToUsage()
        {
            return new GpuUsage(Adapter, EngineType, Math.Clamp(Total, 0, 100));
        }
    }

    // The P/Invoke marshaller constructs this handle for PdhOpenQueryW.
    // ReSharper disable once ClassNeverInstantiated.Local
    private sealed class SafeQuery() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle()
        {
            return Native.PdhCloseQuery(handle) == 0;
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct CounterValue
    {
        [FieldOffset(0)] public uint Status;
        [FieldOffset(8)] public double Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public IntPtr Name;
        public CounterValue Value;
    }

    private static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit,
            int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited,
            out long kernel, out long user);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern uint PdhOpenQueryW(string? source, UIntPtr userData, out SafeQuery query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern uint PdhAddEnglishCounterW(SafeQuery query, string path, UIntPtr userData,
            out IntPtr counter);

        [DllImport("pdh.dll", ExactSpelling = true)]
        public static extern uint PdhCollectQueryData(SafeQuery query);

        [DllImport("pdh.dll", ExactSpelling = true)]
        public static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bytes,
            out uint count, IntPtr buffer);

        [DllImport("pdh.dll", ExactSpelling = true)]
        public static extern uint PdhCloseQuery(IntPtr query);
    }
}
