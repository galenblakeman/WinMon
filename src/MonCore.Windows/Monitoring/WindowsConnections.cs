using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Reads ordinary-user TCP and UDP endpoint ownership through IP Helper tables.</summary>
public static class WindowsConnections
{
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorInvalidData = 13;
    private const int AddressFamilyIpv4 = 2;
    private const int AddressFamilyIpv6 = 23;
    private const int TcpTableOwnerPidAll = 5;
    private const int UdpTableOwnerPid = 1;
    private const int HeaderSize = sizeof(uint);
    private const int MaxTableBytes = 32 * 1024 * 1024;
    private const int Tcp4RowSize = 24;
    private const int Tcp6RowSize = 56;
    private const int Udp4RowSize = 12;
    private const int Udp6RowSize = 28;

    /// <summary>Reads the tables once with a fresh reader; the sampler keeps a <see cref="Reader"/> instead.</summary>
    public static NetworkConnectionsFrame Capture()
    {
        return new Reader().Capture();
    }

    /// <summary>Reads endpoint ownership every tick, reusing table buffers and the previous tick's process start times.</summary>
    /// <remarks>
    /// Windows builds the whole table for every call, including a size probe, and that build is most of the cost on
    /// busy machines. Reading straight into last tick's buffer makes it one build per table.
    /// </remarks>
    public sealed class Reader
    {
        // Process start times are coarse; the margin keeps a process started during the read from passing.
        private static readonly long CreationMarginTicks = TimeSpan.FromMilliseconds(100).Ticks;
        private readonly byte[]?[] _buffers = new byte[]?[4];
        private readonly RowReuse _rows = new();
        private readonly ParsedRows _parsed = new();
        private readonly HashSet<int> _probed = [];
        private Dictionary<int, long> _previous = [];
        private Dictionary<int, long> _current = [];

        public NetworkConnectionsFrame Capture()
        {
            var startedBefore = DateTime.UtcNow.ToFileTimeUtc() - CreationMarginTicks;
            var connections = new List<NetworkConnection>(_rows.Count);
            _parsed.Begin();
            var ipv4 = CaptureFamily(AddressFamilyIpv4, connections, ref _buffers[0], ref _buffers[1], _parsed);
            var ipv6 = CaptureFamily(AddressFamilyIpv6, connections, ref _buffers[2], ref _buffers[3], _parsed);
            var current = _current;
            ProcessCreationTimes.Capture(connections, _probed, current);
            for (var index = 0; index < connections.Count; index++)
            {
                var connection = connections[index];
                // The probed process owned the row if it existed before the read, or if it already held this PID
                // at the previous tick's probe: one process lifetime cannot give a PID up and get it back.
                long? owner = current.TryGetValue(connection.ProcessId, out var started) &&
                              (started < startedBefore ||
                               (_previous.TryGetValue(connection.ProcessId, out var seen) && seen == started))
                    ? started
                    : null;
                // A row kept from the last tick may carry a start time this tick no longer confirms, or lack one.
                if (connection.ProcessCreationTicks != owner)
                    connections[index] = connection with { ProcessCreationTicks = owner };
            }

            _parsed.Commit(connections);
            (_previous, _current) = (current, _previous);
            return new NetworkConnectionsFrame(_rows.Apply(connections), ipv4, ipv6);
        }
    }

    /// <summary>Hands back last tick's row for a socket whose raw table row is unchanged, so it is not parsed again.</summary>
    /// <remarks>Most sockets live for many ticks; parsing each one allocated a row and up to four address objects.</remarks>
    internal sealed class ParsedRows
    {
        private readonly List<RowBytes> _keys = [];
        private Dictionary<RowBytes, NetworkConnection> _previous = [];
        private Dictionary<RowBytes, NetworkConnection> _next = [];

        internal void Begin()
        {
            _keys.Clear();
        }

        /// <summary>Records the row's key in table order and looks up last tick's row for it.</summary>
        internal bool TryGet(ReadOnlySpan<byte> raw, out NetworkConnection row)
        {
            var key = RowBytes.From(raw);
            _keys.Add(key);
            return _previous.TryGetValue(key, out row!);
        }

        /// <summary>Keeps this tick's final rows, which pair one to one with the keys recorded since <see cref="Begin"/>.</summary>
        internal void Commit(List<NetworkConnection> rows)
        {
            _next.Clear();
            for (var index = 0; index < rows.Count; index++) _next[_keys[index]] = rows[index];
            (_previous, _next) = (_next, _previous);
            _keys.Clear();
        }
    }

    /// <summary>One raw table row, at most 56 bytes, zero-padded. The length tells the four row layouts apart.</summary>
    internal readonly record struct RowBytes(int Length, UInt128 A, UInt128 B, UInt128 C, UInt128 D)
    {
        internal static RowBytes From(ReadOnlySpan<byte> raw)
        {
            Span<UInt128> words = stackalloc UInt128[4];
            words.Clear();
            raw.CopyTo(MemoryMarshal.AsBytes(words));
            return new RowBytes(raw.Length, words[0], words[1], words[2], words[3]);
        }
    }

    /// <summary>Hands back last tick's row objects, and its whole list when nothing changed.</summary>
    /// <remarks>
    /// Connection history retains every frame. Sharing unchanged rows keeps one long-lived copy instead of promoting a
    /// fresh copy each tick, which otherwise drives full collections on machines with many sockets.
    /// </remarks>
    internal sealed class RowReuse
    {
        private List<NetworkConnection> _list = [];

        private Dictionary<NetworkConnection, NetworkConnection> _rows = [];

        // Swapped with _rows each tick, so a large table does not allocate a new dictionary every second.
        private Dictionary<NetworkConnection, NetworkConnection> _spare = [];

        internal int Count => _list.Count;

        internal List<NetworkConnection> Apply(List<NetworkConnection> current)
        {
            var rows = _spare;
            rows.Clear();
            var unchanged = current.Count == _list.Count;
            for (var index = 0; index < current.Count; index++)
            {
                if (_rows.TryGetValue(current[index], out var kept)) current[index] = kept;
                unchanged = unchanged && ReferenceEquals(current[index], _list[index]);
                rows.TryAdd(current[index], current[index]);
            }

            if (!unchanged) _list = current;
            (_rows, _spare) = (rows, _rows);
            return _list;
        }
    }

    private static NetworkAddressFamilyStatus CaptureFamily(int family, List<NetworkConnection> connections,
        ref byte[]? tcpBuffer, ref byte[]? udpBuffer, ParsedRows parsed)
    {
        var tcp = ReadInto(ref tcpBuffer, (IntPtr buffer, ref int size) => GetExtendedTcpTable(buffer, ref size,
            false, family, TcpTableOwnerPidAll, 0));
        if (!tcp.Success) return new NetworkAddressFamilyStatus(false, tcp.ErrorCode);
        var udp = ReadInto(ref udpBuffer, (IntPtr buffer, ref int size) => GetExtendedUdpTable(buffer, ref size,
            false, family, UdpTableOwnerPid, 0));
        if (!udp.Success) return new NetworkAddressFamilyStatus(false, udp.ErrorCode);
        if (family == AddressFamilyIpv4)
        {
            if (!IsWellFormed(tcp.Table, Tcp4RowSize) || !IsWellFormed(udp.Table, Udp4RowSize))
                return new NetworkAddressFamilyStatus(false, ErrorInvalidData);
            // Both tables are read and checked before parsing, and parsing cannot fail, so rows go straight in.
            ParseTcp4(tcp.Table, connections, parsed);
            ParseUdp4(udp.Table, connections, parsed);
        }
        else
        {
            if (!IsWellFormed(tcp.Table, Tcp6RowSize) || !IsWellFormed(udp.Table, Udp6RowSize))
                return new NetworkAddressFamilyStatus(false, ErrorInvalidData);
            ParseTcp6(tcp.Table, connections, parsed);
            ParseUdp6(udp.Table, connections, parsed);
        }

        return NetworkAddressFamilyStatus.Success;
    }

    /// <summary>Reads straight into the previous buffer; only a first read or a grown table probes for its size.</summary>
    internal static TableResult ReadInto(ref byte[]? buffer, TableReader read)
    {
        if (buffer is not null)
        {
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            uint result;
            var supplied = buffer.Length;
            try
            {
                result = read(handle.AddrOfPinnedObject(), ref supplied);
            }
            finally
            {
                handle.Free();
            }

            if (result == ErrorSuccess)
                return supplied >= HeaderSize && supplied <= buffer.Length
                    ? new TableResult(buffer, null) { Length = supplied }
                    : new TableResult(null, ErrorInvalidData);
            if (result != ErrorInsufficientBuffer) return new TableResult(null, (int)result);
        }

        var table = ReadTable(read);
        // Leave room to grow so the next tick reads straight into this buffer.
        if (table.Buffer is { } bytes)
            buffer = GC.AllocateUninitializedArray<byte>(
                Math.Min(MaxTableBytes, bytes.Length + bytes.Length / 4 + 4096));
        return table;
    }

    internal delegate uint TableReader(IntPtr buffer, ref int size);

    internal static TableResult ReadTable(TableReader read)
    {
        var size = 0;
        var result = read(IntPtr.Zero, ref size);
        if (result != ErrorInsufficientBuffer || size is < HeaderSize or > MaxTableBytes)
            return new TableResult(null, (int)result);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var buffer = GC.AllocateUninitializedArray<byte>(size);
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                var supplied = size;
                result = read(handle.AddrOfPinnedObject(), ref supplied);
                if (result == ErrorSuccess && supplied is >= HeaderSize and <= MaxTableBytes &&
                    supplied <= buffer.Length)
                    return new TableResult(buffer[..supplied], null);
                if (result == ErrorSuccess) return new TableResult(null, ErrorInvalidData);
                if (result != ErrorInsufficientBuffer || supplied is < HeaderSize or > MaxTableBytes)
                    return new TableResult(null, (int)result);
                size = supplied;
            }
            finally
            {
                handle.Free();
            }
        }

        return new TableResult(null, ErrorInsufficientBuffer);
    }

    internal static void ParseTcp4(ReadOnlySpan<byte> table, List<NetworkConnection> connections,
        ParsedRows? parsed = null)
    {
        for (var offset = HeaderSize; offset < RowsEnd(table, Tcp4RowSize); offset += Tcp4RowSize)
        {
            if (Kept(parsed, table.Slice(offset, Tcp4RowSize), connections)) continue;
            var remote = Ipv4Endpoint(table, offset + 12);
            var state = TcpStateFromTable(ReadUInt32(table, offset));
            connections.Add(new NetworkConnection(unchecked((int)ReadUInt32(table, offset + 20)), null,
                TransportProtocol.Tcp, Ipv4Endpoint(table, offset + 4), IsUnspecified(remote) ? null : remote,
                state));
        }
    }

    internal static void ParseUdp4(ReadOnlySpan<byte> table, List<NetworkConnection> connections,
        ParsedRows? parsed = null)
    {
        for (var offset = HeaderSize; offset < RowsEnd(table, Udp4RowSize); offset += Udp4RowSize)
            if (!Kept(parsed, table.Slice(offset, Udp4RowSize), connections))
                connections.Add(new NetworkConnection(unchecked((int)ReadUInt32(table, offset + 8)), null,
                    TransportProtocol.Udp, Ipv4Endpoint(table, offset)));
    }

    internal static void ParseTcp6(ReadOnlySpan<byte> table, List<NetworkConnection> connections,
        ParsedRows? parsed = null)
    {
        for (var offset = HeaderSize; offset < RowsEnd(table, Tcp6RowSize); offset += Tcp6RowSize)
        {
            if (Kept(parsed, table.Slice(offset, Tcp6RowSize), connections)) continue;
            var remote = Ipv6Endpoint(table, offset + 24, offset + 40, offset + 44);
            var state = TcpStateFromTable(ReadUInt32(table, offset + 48));
            connections.Add(new NetworkConnection(unchecked((int)ReadUInt32(table, offset + 52)), null,
                TransportProtocol.Tcp, Ipv6Endpoint(table, offset, offset + 16, offset + 20),
                IsUnspecified(remote) ? null : remote, state));
        }
    }

    internal static void ParseUdp6(ReadOnlySpan<byte> table, List<NetworkConnection> connections,
        ParsedRows? parsed = null)
    {
        for (var offset = HeaderSize; offset < RowsEnd(table, Udp6RowSize); offset += Udp6RowSize)
            if (!Kept(parsed, table.Slice(offset, Udp6RowSize), connections))
                connections.Add(new NetworkConnection(unchecked((int)ReadUInt32(table, offset + 24)), null,
                    TransportProtocol.Udp, Ipv6Endpoint(table, offset, offset + 16, offset + 20)));
    }

    private static bool Kept(ParsedRows? parsed, ReadOnlySpan<byte> row, List<NetworkConnection> connections)
    {
        if (parsed is null || !parsed.TryGet(row, out var kept)) return false;
        connections.Add(kept);
        return true;
    }

    /// <summary>The offset just past the last whole row the header claims and the bytes hold.</summary>
    private static int RowsEnd(ReadOnlySpan<byte> table, int rowSize)
    {
        if (table.Length < HeaderSize) return 0;
        var rows = Math.Min(ReadUInt32(table, 0), (uint)((table.Length - HeaderSize) / rowSize));
        return HeaderSize + checked((int)rows * rowSize);
    }

    internal static bool IsWellFormed(ReadOnlySpan<byte> table, int rowSize)
    {
        return table.Length >= HeaderSize &&
               ReadUInt32(table, 0) <= (uint)((table.Length - HeaderSize) / rowSize);
    }

    private static TcpState? TcpStateFromTable(uint state)
    {
        return state is >= 1 and <= 12 ? (TcpState)state : null;
    }

    private static bool IsUnspecified(IPEndPoint endpoint)
    {
        return endpoint.Port == 0 &&
               (endpoint.Address.Equals(IPAddress.Any) || endpoint.Address.Equals(IPAddress.IPv6Any));
    }

    private static IPEndPoint Ipv4Endpoint(ReadOnlySpan<byte> row, int offset)
    {
        return new IPEndPoint(new IPAddress(row.Slice(offset, 4)), Port(ReadUInt32(row, offset + 4)));
    }

    private static IPEndPoint Ipv6Endpoint(ReadOnlySpan<byte> row, int addressOffset, int scopeOffset, int portOffset)
    {
        return new IPEndPoint(new IPAddress(row.Slice(addressOffset, 16), ReadUInt32(row, scopeOffset)),
            Port(ReadUInt32(row, portOffset)));
    }

    private static int Port(uint networkOrder)
    {
        return (ushort)IPAddress.NetworkToHostOrder(unchecked((short)networkOrder));
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, int offset)
    {
        return MemoryMarshal.Read<uint>(bytes.Slice(offset, sizeof(uint)));
    }

    /// <summary>A table read; a reused <see cref="Buffer"/> can be longer than the table it holds.</summary>
    internal sealed record TableResult(byte[]? Buffer, int? ErrorCode)
    {
        public int Length { get; init; } = Buffer?.Length ?? 0;
        public bool Success => Buffer is not null;
        public ReadOnlySpan<byte> Table => Buffer.AsSpan(0, Length);
    }

    private static class ProcessCreationTimes
    {
        private const uint ProcessQueryLimitedInformation = 0x1000;

        /// <summary>Fills <paramref name="result"/> with the start time of each distinct owner that can be opened.</summary>
        internal static void Capture(List<NetworkConnection> connections, HashSet<int> probed,
            Dictionary<int, long> result)
        {
            probed.Clear();
            result.Clear();
            foreach (var connection in connections)
            {
                var processId = connection.ProcessId;
                if (!probed.Add(processId)) continue;
                try
                {
                    using var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
                    if (!handle.IsInvalid && GetProcessTimes(handle, out var creation, out _, out _, out _))
                        result[processId] = creation;
                }
                catch (Exception ex) when (ex is ArgumentException or Win32Exception)
                {
                }
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit,
            int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit,
            out long kernel, out long user);
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size,
        [MarshalAs(UnmanagedType.Bool)] bool order,
        int addressFamily, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size,
        [MarshalAs(UnmanagedType.Bool)] bool order,
        int addressFamily, int tableClass, uint reserved);
}