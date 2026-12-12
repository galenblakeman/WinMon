using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32.SafeHandles;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Collect memory, system-volume activity, one network link, and busiest-engine GPU utilization.</summary>
internal sealed class WindowsResourceSampler : IDisposable
{
    private readonly WindowsGpuSampler _gpu = new();

    private readonly WindowsCpuClock _cpuClock = new();
    private readonly MemoryPressureCounter _memoryPressure = new();
    private readonly WindowsThermalZones _thermalZones = new();

    // Capabilities describe what this collector has observed during its session, not the latest read's quality.
    internal bool HasTemperature => Volatile.Read(ref _hasTemperature);
    private bool _hasTemperature;

    // Enumerating adapters costs far more than reading one adapter's counters, so the candidate list is
    // refreshed only when Windows reports a network change, or every 30 seconds for speed changes.
    private static readonly long CandidateLifetime = 30 * Stopwatch.Frequency;
    private NetworkInterface[]? _candidates;
    private NetworkInterfaceChoice[]? _networkChoices;
    private long _candidatesRead;
    private int _networkChanged = 1;

    public WindowsResourceSampler()
    {
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        Volatile.Write(ref _networkChanged, 1);
    }

    private readonly DiskCounter _primaryDisk = new();
    private readonly DiskCounter _secondaryDisk = new();
    private readonly WindowsDiskTemperature _primaryTemperature = new();
    private readonly WindowsDiskTemperature _secondaryTemperature = new();
    private NetworkObservation? _previousNetwork;
    private NetworkObservation? _networkStart;
    private string? _networkInterfaceId;

    internal static async Task<(double? LatencyMilliseconds, DateTimeOffset? LatencyUtc, double? TemperatureCelsius)>
        ReadVolumeHealthAsync(string volume, CancellationToken token)
    {
        if (volume is not { Length: 2 } || !char.IsAsciiLetter(volume[0]) || volume[1] != ':')
            throw new ArgumentException("Expected a drive letter followed by a colon.", nameof(volume));
        token.ThrowIfCancellationRequested();
        var temperature = Task.Run(() => WindowsDiskTemperature.Query(volume), token);
        var latency = ReadVolumeLatencyAsync(volume, token);
        await Task.WhenAll(latency, temperature).ConfigureAwait(false);
        var (milliseconds, timestamp) = await latency.ConfigureAwait(false);
        return (milliseconds, timestamp, await temperature.ConfigureAwait(false));
    }

    internal static async Task<(double? Milliseconds, DateTimeOffset? TimestampUtc)> ReadVolumeLatencyAsync(
        string volume, CancellationToken token)
    {
        try
        {
            Check(Native.PdhOpenQueryW(null, UIntPtr.Zero, out var opened));
            using var query = opened;
            var counter = AddDiskResponseCounter(query, volume);
            if (counter == IntPtr.Zero) return (null, null);
            Check(Native.PdhCollectQueryData(query));
            var start = Stopwatch.GetTimestamp();
            await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
            Check(Native.PdhCollectQueryData(query));
            var value = ReadCounter(counter) * 1000;
            return Stopwatch.GetElapsedTime(start) <= TimeSpan.FromSeconds(5) &&
                   value is >= 0 and < double.PositiveInfinity
                ? (value, DateTimeOffset.UtcNow)
                : (null, null);
        }
        catch (Win32Exception)
        {
            return (null, null);
        }
    }

    public MonitorSample Sample(MonitorSample cpu, string? primaryDrive = null, string? secondaryDrive = null,
        string? networkInterfaceId = null, CpuTemperatureReading? cpuTemperature = null,
        IReadOnlyList<HardwareFanReading>? hardwareFans = null, bool includeDiskTemperatures = false,
        string? gpuDeviceId = null, bool includeGpuDeviceIdentity = false, bool trendsOnly = false)
    {
        var reset = cpu.IsGap;
        if (reset) Reset();
        var pressure = _memoryPressure.Read();
        var (clock, limit, flags, thermalZones) = trendsOnly
            ? (null, null, null, Array.Empty<ThermalZoneReading>())
            : ReadProcessorDetails(pressure, cpu.TotalCpuPercent, reset);
        var result = new ResourceSample
        {
            CpuClockMhz = clock,
            CpuKernelPercent = cpu.Resources.CpuKernelPercent,
            CpuPerformanceLimitPercent = limit,
            CpuPerformanceLimitFlags = flags,
            ThermalZones = thermalZones,
            CpuTemperature = cpuTemperature,
            HardwareFans = hardwareFans ?? []
        };
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (Native.GlobalMemoryStatusEx(ref memory) && memory.TotalPhysical > 0 &&
            memory.AvailablePhysical <= memory.TotalPhysical)
            result = result with
            {
                TotalMemoryBytes = memory.TotalPhysical,
                UsedMemoryBytes = memory.TotalPhysical - memory.AvailablePhysical
            };
        var performance = new PerformanceInfo { Size = (uint)Marshal.SizeOf<PerformanceInfo>() };
        if (Native.GetPerformanceInfo(ref performance, performance.Size))
            result = result with
            {
                AvailableMemoryBytes = performance.PhysicalAvailablePages.ToUInt64() * performance.PageSize.ToUInt64(),
                CommittedBytes = performance.CommitTotalPages.ToUInt64() * performance.PageSize.ToUInt64(),
                CommitLimitBytes = performance.CommitLimitPages.ToUInt64() * performance.PageSize.ToUInt64(),
                CachedBytes = performance.SystemCachePages.ToUInt64() * performance.PageSize.ToUInt64(),
                PagedPoolBytes = performance.KernelPagedPages.ToUInt64() * performance.PageSize.ToUInt64(),
                NonPagedPoolBytes = performance.KernelNonPagedPages.ToUInt64() * performance.PageSize.ToUInt64(),
                ProcessCount = performance.ProcessCount, ThreadCount = performance.ThreadCount,
                HandleCount = performance.HandleCount
            };
        result = ApplyMemoryPressure(result, pressure, cpu.Processes);
        result = result with { HandleCount = cpu.Resources.HandleCount ?? result.HandleCount };

        // PDH failures only make disk unavailable; they never stop memory, network or CPU.
        var primary = _primaryDisk.Read(primaryDrive ?? Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\'));
        var secondary = _secondaryDisk.Read(secondaryDrive);
        result = result with
        {
            DiskName = primary.Name, DiskActivePercent = primary.Active, DiskBytesPerSecond = primary.Bytes,
            DiskTemperatureCelsius = _primaryTemperature.Read(includeDiskTemperatures ? primary.Name : null),
            DiskReadBytesPerSecond = primary.Read, DiskWriteBytesPerSecond = primary.Write,
            DiskResponseSeconds = primary.Response, DiskQueueLength = primary.Queue,
            DiskFreeBytes = primary.Free, DiskTotalBytes = primary.Total,
            SecondaryDiskName = secondary.Name, SecondaryDiskActivePercent = secondary.Active,
            SecondaryDiskTemperatureCelsius =
            _secondaryTemperature.Read(includeDiskTemperatures ? secondary.Name : null),
            SecondaryDiskBytesPerSecond = secondary.Bytes,
            SecondaryDiskReadBytesPerSecond = secondary.Read,
            SecondaryDiskWriteBytesPerSecond = secondary.Write,
            SecondaryDiskResponseSeconds = secondary.Response,
            SecondaryDiskQueueLength = secondary.Queue,
            SecondaryDiskFreeBytes = secondary.Free, SecondaryDiskTotalBytes = secondary.Total
        };
        try
        {
            result = ReadNetwork(result, networkInterfaceId);
        }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException)
        {
            Trace.TraceWarning("Network counters unavailable: {0}", ex.Message);
            _previousNetwork = null;
            _networkStart = null;
            _candidates = null;
            _networkChoices = null;
        }

        var sampled = _gpu.Sample(cpu with { Resources = result }, reset, gpuDeviceId, includeGpuDeviceIdentity,
            trendsOnly);
        if (HasTemperatureReading(result, sampled.Resources))
            Volatile.Write(ref _hasTemperature, true);
        return sampled;
    }

    private (double?, double?, uint?, IReadOnlyList<ThermalZoneReading>) ReadProcessorDetails(
        MemoryPressureReading pressure, double? cpuPercent, bool reset) =>
        (_cpuClock.ReadMhz(pressure.ProcessorPerformancePercent), pressure.ProcessorPerformanceLimitPercent,
            pressure.ProcessorPerformanceLimitFlags, _thermalZones.Read(pressure.ThermalZones, cpuPercent, reset));

    private static bool HasTemperatureReading(ResourceSample resources, ResourceSample sampledResources)
    {
        return resources.CpuTemperature is not null || resources.CpuPerformanceLimitPercent is not null ||
               resources.ThermalZones.Count > 0 ||
               sampledResources.GpuThermals.Count > 0 || resources.DiskTemperatureCelsius is not null ||
               resources.SecondaryDiskTemperatureCelsius is not null;
    }

    public void Reset()
    {
        _gpu.Reset();
        _memoryPressure.Reset();
        _thermalZones.Reset();
        _primaryDisk.Reset();
        _secondaryDisk.Reset();
        _primaryTemperature.Reset();
        _secondaryTemperature.Reset();
        _previousNetwork = null;
        // A gap invalidates rates, not totals: the adapter's counters keep counting through it.
    }

    internal static ResourceSample ApplyMemoryPressure(ResourceSample result, MemoryPressureReading pressure,
        IReadOnlyList<ProcessUsage> processes)
    {
        var compression = processes.FirstOrDefault(process =>
            string.Equals(process.Name, "MemCompression", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(process.Name, "Memory Compression", StringComparison.OrdinalIgnoreCase));
        return result with
        {
            PagingReadsPerSecond = pressure.PagingReadsPerSecond,
            StandbyBytes = pressure.StandbyBytes,
            ModifiedBytes = pressure.ModifiedBytes,
            FreeBytes = pressure.FreeBytes,
            CompressionStoreBytes = compression?.WorkingSetBytes
        };
    }

    // Each volume owns its query and baseline so a missing drive cannot invalidate the other.
    private sealed class DiskCounter
    {
        private string? _name;
        private SafePdhQuery? _query;
        private IntPtr _idleCounter, _bytesCounter, _readCounter, _writeCounter, _responseCounter, _queueCounter;
        private bool _baseline;
        private long _timestamp;
        private readonly DiskSpaceReader _spaceReader = new();

        public (string Name, double? Active, double? Bytes, double? Read, double? Write,
            double? Response, double? Queue, ulong? Free, ulong? Total) Read(string? name)
        {
            if (_name != name)
            {
                Reset();
                _name = name;
            }

            if (name is null) return ("", null, null, null, null, null, null, null, null);
            var space = _spaceReader.Read(name, Stopwatch.GetTimestamp());
            var free = space?.Free;
            var total = space?.Total;
            try
            {
                EnsureQuery(name);

                Check(Native.PdhCollectQueryData(_query));
                var now = Stopwatch.GetTimestamp();
                var interval = (now - _timestamp) / (double)Stopwatch.Frequency;
                var valid = _baseline && interval is > 0 and <= 5;
                _timestamp = now;
                _baseline = true;
                if (!valid) return (name, null, null, null, null, null, null, free, total);
                var idle = ReadCounter(_idleCounter);
                var bytes = ReadCounter(_bytesCounter);
                var read = ReadCounter(_readCounter);
                var write = ReadCounter(_writeCounter);
                var response = ReadCounter(_responseCounter);
                var queue = ReadCounter(_queueCounter);
                // Reconnects need a fresh query and two observations, never a stale delta.
                if (idle is not null && bytes is not null)
                    return (name, Math.Clamp(100 - idle.Value, 0, 100), bytes, read, write, response, queue,
                        free, total);
                ResetQuery();
                return (name, null, null, null, null, null, null, free, total);
            }
            catch (Win32Exception ex)
            {
                Trace.TraceWarning("Disk {0} counters unavailable: {1}", name, ex.Message);
                ResetQuery();
                return (name, null, null, null, null, null, null, free, total);
            }
        }

        [MemberNotNull(nameof(_query))]
        private void EnsureQuery(string name)
        {
            if (_query is not null) return;
            Check(Native.PdhOpenQueryW(null, UIntPtr.Zero, out var opened));
            _query = opened;
            Check(Native.PdhAddEnglishCounterW(_query, $@"\LogicalDisk({name})\% Idle Time", UIntPtr.Zero,
                out _idleCounter));
            Check(Native.PdhAddEnglishCounterW(_query, $@"\LogicalDisk({name})\Disk Bytes/sec", UIntPtr.Zero,
                out _bytesCounter));
            _readCounter = AddOptionalCounter(_query, $@"\LogicalDisk({name})\Disk Read Bytes/sec");
            _writeCounter = AddOptionalCounter(_query, $@"\LogicalDisk({name})\Disk Write Bytes/sec");
            _responseCounter = AddDiskResponseCounter(_query, name);
            _queueCounter = AddOptionalCounter(_query, $@"\LogicalDisk({name})\Current Disk Queue Length");
        }

        public void Reset()
        {
            ResetQuery();
            _spaceReader.Reset();
        }

        private void ResetQuery()
        {
            _query?.Dispose();
            _query = null;
            _idleCounter = _bytesCounter =
                _readCounter = _writeCounter = _responseCounter = _queueCounter = IntPtr.Zero;
            _baseline = false;
        }
    }

    internal sealed class DiskSpaceReader(Func<string, Task<(ulong Free, ulong Total)?>>? read = null)
    {
        private static readonly long RefreshInterval = 30 * Stopwatch.Frequency;
        private static readonly long MaximumAge = 2 * RefreshInterval;
        private readonly Func<string, Task<(ulong Free, ulong Total)?>> _read = read ?? StartRead;
        private Task<(ulong Free, ulong Total)?>? _pending;
        private (ulong Free, ulong Total)? _space;
        private long _observedAt;
        private long _nextRead;
        private bool _discardPending;

        internal (ulong Free, ulong Total)? Read(string name, long now)
        {
            if (_pending is { IsCompleted: true } finished)
            {
                if (finished.IsCompletedSuccessfully && !_discardPending)
                {
                    _space = finished.Result;
                    _observedAt = now;
                }

                _ = finished.Exception;
                _pending = null;
                _discardPending = false;
            }

            if (_pending is null && now >= _nextRead)
            {
                _nextRead = now + RefreshInterval;
                _pending = _read(name);
            }

            return now - _observedAt <= MaximumAge ? _space : null;
        }

        internal void Reset()
        {
            _space = null;
            _nextRead = 0;
            _discardPending = _pending is not null;
        }

        private static Task<(ulong Free, ulong Total)?> StartRead(string name)
        {
            return Task.Run<(ulong, ulong)?>(() =>
            {
                try
                {
                    var drive = new DriveInfo(name + "\\");
                    return drive.IsReady
                        ? ((ulong)Math.Max(0, drive.AvailableFreeSpace), (ulong)Math.Max(0, drive.TotalSize))
                        : null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                               or NotSupportedException or SecurityException)
                {
                    return null;
                }
            });
        }
    }

    private ResourceSample ReadNetwork(ResourceSample result, string? networkInterfaceId)
    {
        if (!string.Equals(_networkInterfaceId, networkInterfaceId, StringComparison.OrdinalIgnoreCase))
        {
            _networkInterfaceId = networkInterfaceId;
            _previousNetwork = null;
            _networkStart = null;
        }

        var now = Stopwatch.GetTimestamp();
        if (_candidates is null || Interlocked.Exchange(ref _networkChanged, 0) != 0 ||
            now - _candidatesRead > CandidateLifetime)
        {
            _candidates =
            [
                .. NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n is
                    {
                        OperationalStatus: OperationalStatus.Up,
                        NetworkInterfaceType: NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
                    })
                    .OrderBy(n => n.Id, StringComparer.Ordinal)
            ];
            _networkChoices =
            [
                .. _candidates.Select(network => new NetworkInterfaceChoice(network.Id,
                    network.GetIPProperties().GatewayAddresses.Count > 0, network.Speed))
            ];
            _candidatesRead = now;
        }

        var selectedId = SelectNetworkId(_networkChoices ?? [], _previousNetwork?.Id, networkInterfaceId);
        var network = selectedId is null
            ? null
            : _candidates!.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, selectedId, StringComparison.OrdinalIgnoreCase));
        if (network is null)
        {
            _previousNetwork = null;
            _networkStart = null;
            return result;
        }

        var stats = network.GetIPStatistics();
        var observation = new NetworkObservation(network.Id, network.Speed, Stopwatch.GetTimestamp(),
            stats.BytesReceived, stats.BytesSent);
        var prior = _previousNetwork;
        _previousNetwork = observation;
        var totals = NetworkTotals(_networkStart, observation);
        _networkStart = totals.Start;
        result = result with
        {
            NetworkName = network.Name, NetworkId = network.Id,
            LinkBitsPerSecond = observation.Speed > 0 ? observation.Speed : null,
            ReceivedBytesSinceStart = totals.Received,
            SentBytesSinceStart = totals.Sent
        };
        return result with
        {
            ReceiveBytesPerSecond = NetworkRate(prior, observation, true),
            SendBytesPerSecond = NetworkRate(prior, observation, false)
        };
    }

    /// <summary>Choose one connected adapter without ever merging interfaces or falling back from a manual choice.</summary>
    internal static string? SelectNetworkId(IReadOnlyList<NetworkInterfaceChoice> candidates, string? previousId,
        string? networkInterfaceId)
    {
        if (networkInterfaceId is not null)
            return candidates.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, networkInterfaceId, StringComparison.OrdinalIgnoreCase))?.Id;
        if (previousId is not null && candidates.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, previousId, StringComparison.OrdinalIgnoreCase)) is { } previous)
            return previous.Id;
        return candidates.OrderByDescending(candidate => candidate.HasGateway)
            .ThenByDescending(candidate => candidate.Speed)
            .Select(candidate => candidate.Id).FirstOrDefault();
    }

    public static double? NetworkRate(NetworkObservation? prior, NetworkObservation current, bool receive)
    {
        if (prior is null || prior.Id != current.Id || prior.Speed != current.Speed) return null;
        var before = receive ? prior.Received : prior.Sent;
        var after = receive ? current.Received : current.Sent;
        if (before < 0 || after < 0) return null;
        return ResourceRates.PerSecond((ulong)before, (ulong)after,
            (current.Timestamp - prior.Timestamp) / (double)Stopwatch.Frequency);
    }

    public static (ulong? Received, ulong? Sent, NetworkObservation Start) NetworkTotals(
        NetworkObservation? start, NetworkObservation current)
    {
        // Unlike a rate, a total survives a link-speed change, which Wi-Fi makes often.
        if (start is null || start.Id != current.Id ||
            start.Received < 0 || start.Sent < 0 ||
            current.Received < start.Received || current.Sent < start.Sent)
            start = current;
        return (current.Received >= 0 && start.Received >= 0
                ? (ulong)(current.Received - start.Received)
                : null,
            current.Sent >= 0 && start.Sent >= 0
                ? (ulong)(current.Sent - start.Sent)
                : null,
            start);
    }

    private static double? ReadCounter(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        var code = Native.PdhGetFormattedCounterValue(counter, 0x200 | 0x1000, out _, out var value);
        return code == 0 && value.Status is 0 or 1 && double.IsFinite(value.Value) && value.Value >= 0
            ? value.Value
            : null;
    }

    private static IntPtr AddOptionalCounter(SafePdhQuery query, string path)
    {
        var status = Native.PdhAddEnglishCounterW(query, path, UIntPtr.Zero, out var counter);
        if (status == 0) return counter;
        Trace.TraceWarning("Optional disk counter unavailable ({0}): 0x{1:X8}", path, status);
        return IntPtr.Zero;
    }

    private static IntPtr AddDiskResponseCounter(SafePdhQuery query, string volume)
    {
        return AddOptionalCounter(query, $@"\LogicalDisk({volume})\Avg. Disk sec/Transfer");
    }

    private static void Check(uint status)
    {
        if (status != 0) throw new Win32Exception(unchecked((int)status));
    }

    public void Dispose()
    {
        // NetworkChange events are static and would otherwise keep this sampler alive.
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        Reset();
        _memoryPressure.Dispose();
        _thermalZones.Dispose();
    }

    public sealed record NetworkObservation(string Id, long Speed, long Timestamp, long Received, long Sent);

    internal sealed record NetworkInterfaceChoice(string Id, bool HasGateway, long Speed);

    // The P/Invoke marshaller constructs this handle for PdhOpenQueryW.
    // ReSharper disable once ClassNeverInstantiated.Local
    private sealed class SafePdhQuery() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle()
        {
            return Native.PdhCloseQuery(handle) == 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;

        public ulong TotalPhysical,
            AvailablePhysical,
            TotalPageFile,
            AvailablePageFile,
            TotalVirtual,
            AvailableVirtual,
            AvailableExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInfo
    {
        public uint Size;
        public UIntPtr CommitTotalPages, CommitLimitPages, CommitPeakPages;
        public UIntPtr PhysicalTotalPages, PhysicalAvailablePages, SystemCachePages;
        public UIntPtr KernelTotalPages, KernelPagedPages, KernelNonPagedPages;
        public UIntPtr PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct CounterValue
    {
        [FieldOffset(0)] public uint Status;
        [FieldOffset(8)] public double Value;
    }

    private static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        [DllImport("psapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetPerformanceInfo(ref PerformanceInfo info, uint size);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern uint PdhOpenQueryW(string? source, UIntPtr userData, out SafePdhQuery query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern uint PdhAddEnglishCounterW(SafePdhQuery query, string path, UIntPtr userData,
            out IntPtr counter);

        [DllImport("pdh.dll", ExactSpelling = true)]
        public static extern uint PdhCollectQueryData(SafePdhQuery query);

        [DllImport("pdh.dll", ExactSpelling = true)]
        public static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type,
            out CounterValue value);

        [DllImport("pdh.dll", ExactSpelling = true)]
        public static extern uint PdhCloseQuery(IntPtr query);
    }
}
