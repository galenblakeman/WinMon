using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using MonCore.Monitoring;
using static MonCore.Windows.Monitoring.PdhNative;

namespace MonCore.Windows.Monitoring;

/// <summary>Pair adapter-wide dedicated usage with DXGI capacity for the same adapter LUID.</summary>
internal sealed class WindowsGpuMemory : IDisposable
{
    private ICounters? _counters;
    private readonly Func<ICounters> _openCounters;
    private readonly Func<Dictionary<string, string>, IReadOnlyDictionary<string, ulong>> _readCapacities;
    private IReadOnlyDictionary<string, ulong> _capacities = new Dictionary<string, ulong>();
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private long _capacitiesRead;
    private readonly Dictionary<string, WindowsGpuSampler.EngineInstance?> _instances = new(StringComparer.Ordinal);

    /// <summary>GPU memory by process ID on the adapter of the last <see cref="Attach"/>.</summary>
    public Dictionary<int, ulong> ProcessBytes { get; } = [];

    public WindowsGpuMemory() : this(() => new NativeCounters(), names => ReadCapacities(names))
    {
    }

    internal WindowsGpuMemory(Func<ICounters> openCounters,
        Func<Dictionary<string, string>, IReadOnlyDictionary<string, ulong>> readCapacities)
    {
        _openCounters = openCounters;
        _readCapacities = readCapacities;
    }

    public ResourceSample Attach(ResourceSample sample)
    {
        ProcessBytes.Clear();
        try
        {
            var now = Stopwatch.GetTimestamp();
            if (_capacitiesRead == 0 || now - _capacitiesRead > 30 * Stopwatch.Frequency)
            {
                _names.Clear();
                _capacities = _readCapacities(_names);
                _capacitiesRead = now;
            }

            var name = _names.GetValueOrDefault(sample.GpuId);
            if (name is null) return sample;
            sample = sample with { GpuName = name };
            _capacities.TryGetValue(sample.GpuId, out var capacity);
            _counters ??= _openCounters();
            _counters.Collect();
            var used = SelectUsage(_counters.ReadDedicated(), sample.GpuId);
            ulong? shared = null;
            try
            {
                shared = SelectUsage(_counters.ReadShared(), sample.GpuId);
            }
            catch (Win32Exception ex)
            {
                Trace.TraceWarning("GPU shared-memory reading unavailable: {0}", ex.Message);
                // Keep the counter: a transient formatting failure must not disable future reads.
            }

            try
            {
                ReadProcessBytes(_counters.ReadProcesses(_instances), sample.GpuId);
            }
            catch (Win32Exception ex)
            {
                Trace.TraceWarning("Process GPU memory reading unavailable: {0}", ex.Message);
            }

            return sample with
            {
                GpuMemoryUsedBytes = capacity == 0 ? null : used,
                GpuMemoryTotalBytes = used is null || capacity == 0 ? null : capacity,
                GpuSharedMemoryUsedBytes = shared
            };
        }
        catch (Exception ex) when (ex is Win32Exception or COMException)
        {
            Trace.TraceWarning("GPU memory unavailable: {0}", ex.Message);
            Dispose();
            return sample;
        }
    }

    private void ReadProcessBytes(WindowsGpuSampler.EngineCounter[] counters, string adapter)
    {
        // Names recur every second, so parse each once; drop the names of exited processes now and then.
        if (_instances.Count > 2 * counters.Length + 64) _instances.Clear();
        foreach (var counter in counters)
        {
            if (!_instances.TryGetValue(counter.Name, out var instance))
                _instances[counter.Name] = instance =
                    WindowsGpuSampler.ParseInstance(counter.Name + "_eng_0_engtype_Memory");
            if (instance?.ProcessId is { } id && instance.Adapter == adapter && counter.Status is 0 or 1 &&
                double.IsFinite(counter.Value) && counter.Value is >= 0 and < ulong.MaxValue)
                ProcessBytes[id] = (ulong)counter.Value;
        }
    }

    public static ulong? SelectUsage(IEnumerable<WindowsGpuSampler.EngineCounter> counters, string adapter)
    {
        ulong? usage = null;
        foreach (var counter in counters)
        {
            var instance = WindowsGpuSampler.ParseInstance("pid_0_" + counter.Name + "_eng_0_engtype_Memory");
            if (instance?.Adapter != adapter) continue;
            // A missing, invalid or ambiguous adapter reading must never become zero or another GPU's usage.
            if (usage is not null || counter.Status is not (0 or 1) || !double.IsFinite(counter.Value) ||
                counter.Value < 0 || counter.Value >= ulong.MaxValue) return null;
            usage = (ulong)counter.Value;
        }

        return usage;
    }

    public static IReadOnlyDictionary<string, ulong> ReadCapacities(Dictionary<string, string>? names = null,
        List<WindowsGpuDevice>? devices = null, HashSet<string>? software = null)
    {
        var result = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var iid = new Guid("770AAE78-F26F-4DBA-A829-253C83D1B387"); // IDXGIFactory1
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref iid, out var factory));
        try
        {
            // IDXGIFactory1::EnumAdapters1 follows IUnknown, IDXGIObject and IDXGIFactory (slot 12).
            var enumerate = Method<EnumAdapters>(factory, 12);
            for (uint index = 0;; index++)
            {
                var status = enumerate(factory, index, out var adapter);
                if (status == unchecked((int)0x887A0002)) break; // DXGI_ERROR_NOT_FOUND
                Marshal.ThrowExceptionForHR(status);
                try
                {
                    // IDXGIAdapter1::GetDesc1 follows IDXGIAdapter (slot 10).
                    Marshal.ThrowExceptionForHR(Method<GetDesc>(adapter, 10)(adapter, out var description));
                    var id = $"0x{description.LuidHigh:x8}_0x{description.LuidLow:x8}/0";
                    names?[id] = description.Description.TrimEnd('\0', ' ');
                    if ((description.Flags & 2) != 0)
                    {
                        software?.Add(id);
                        continue; // Software adapter has no physical capacity.
                    }

                    if (devices is not null)
                        WindowsGpuDevices.Add(devices, description.LuidLow, description.LuidHigh,
                            description.Description.TrimEnd('\0', ' '));
                    // DXGI describes one adapter. Do not reuse its capacity for linked physical GPUs.
                    result[id] = description.DedicatedVideoMemory.ToUInt64();
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
        }
        finally
        {
            Marshal.Release(factory);
        }

        return result;
    }

    internal static void WithStressAdapter(string adapterId, Action<IntPtr> use)
    {
        var iid = new Guid("770AAE78-F26F-4DBA-A829-253C83D1B387");
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref iid, out var factory));
        try
        {
            var enumerate = Method<EnumAdapters>(factory, 12);
            for (uint index = 0;; index++)
            {
                var result = enumerate(factory, index, out var adapter);
                if (result == unchecked((int)0x887A0002)) break;
                Marshal.ThrowExceptionForHR(result);
                try
                {
                    Marshal.ThrowExceptionForHR(Method<GetDesc>(adapter, 10)(adapter, out var description));
                    var id = $"0x{description.LuidHigh:x8}_0x{description.LuidLow:x8}/0";
                    if ((description.Flags & 2) != 0 || !string.Equals(id, adapterId, StringComparison.Ordinal))
                        continue;
                    use(adapter);
                    return;
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
        }
        finally
        {
            Marshal.Release(factory);
        }

        throw new InvalidOperationException("The selected hardware graphics adapter is unavailable.");
    }

    private static T Method<T>(IntPtr instance, int slot) where T : Delegate
    {
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance),
            slot * IntPtr.Size));
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters(IntPtr factory, uint index, out IntPtr adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int GetDesc(IntPtr adapter, out AdapterDescription description);

    // https://learn.microsoft.com/windows/win32/api/dxgi/ns-dxgi-dxgi_adapter_desc1
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;

        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow, LuidHigh, Flags;
    }

    private static void Check(uint status)
    {
        if (status != 0) throw new Win32Exception(unchecked((int)status));
    }

    public void Dispose()
    {
        _counters?.Dispose();
        _counters = null;
    }

    internal interface ICounters : IDisposable
    {
        void Collect();
        WindowsGpuSampler.EngineCounter[] ReadDedicated();
        WindowsGpuSampler.EngineCounter[] ReadShared();

        /// <param name="known">Instance names from earlier passes, whose strings are reused.</param>
        WindowsGpuSampler.EngineCounter[] ReadProcesses(Dictionary<string, WindowsGpuSampler.EngineInstance?> known);
    }

    private sealed class NativeCounters : ICounters
    {
        private readonly PdhNative.Query _query;
        private readonly IntPtr _dedicated, _shared, _processes;

        public NativeCounters()
        {
            Check(PdhOpenQueryW(null, UIntPtr.Zero, out _query));
            try
            {
                Check(PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", UIntPtr.Zero,
                    out _dedicated));
                var status = PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Shared Usage", UIntPtr.Zero,
                    out _shared);
                if (status != 0)
                {
                    Trace.TraceWarning("GPU shared-memory counter unavailable: 0x{0:X8}", status);
                    _shared = IntPtr.Zero;
                }

                // Not Dedicated Usage: summed over processes it can exceed the memory the adapter has.
                status = PdhAddEnglishCounterW(_query, @"\GPU Process Memory(*)\Local Usage", UIntPtr.Zero,
                    out _processes);
                if (status != 0)
                {
                    Trace.TraceWarning("Process GPU memory counter unavailable: 0x{0:X8}", status);
                    _processes = IntPtr.Zero;
                }
            }
            catch
            {
                _query.Dispose();
                throw;
            }
        }

        public void Collect()
        {
            Check(PdhCollectQueryData(_query));
        }

        public WindowsGpuSampler.EngineCounter[] ReadDedicated()
        {
            return WindowsGpuSampler.ReadCounters(_dedicated);
        }

        public WindowsGpuSampler.EngineCounter[] ReadShared()
        {
            return _shared == IntPtr.Zero
                ? []
                : WindowsGpuSampler.ReadCounters(_shared);
        }

        public WindowsGpuSampler.EngineCounter[] ReadProcesses(
            Dictionary<string, WindowsGpuSampler.EngineInstance?> known)
        {
            return _processes == IntPtr.Zero
                ? []
                : WindowsGpuSampler.ReadCounters(_processes, known);
        }

        public void Dispose()
        {
            _query.Dispose();
        }
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
}