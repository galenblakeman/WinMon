using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace MonCore.Monitoring;

/// <summary>The monotonic clocks a restart file is stamped and checked with; injectable for tests.</summary>
/// <param name="Timestamp">Stopwatch ticks, which keep counting across process restarts on the same boot.</param>
/// <param name="TickCount">Milliseconds since boot, a second clock to cross-check the first.</param>
/// <param name="Frequency">Stopwatch ticks per second.</param>
public sealed record RestartClock(Func<long> Timestamp, Func<long> TickCount, long Frequency)
{
    public static RestartClock System { get; } =
        new(Stopwatch.GetTimestamp, () => Environment.TickCount64, Stopwatch.Frequency);

    public double SecondsSince(long start)
    {
        return (Timestamp() - start) / (double)Frequency;
    }
}

/// <summary>What a restart file restored: compacted samples oldest first, and the usage ledger when it was valid.</summary>
/// <param name="LiveOffset">
/// Ticks to add to this process's live samples so they follow the restored ones. It is non-zero when the saving
/// process had itself rebased history after a reboot: its samples then sit ahead of the shared Stopwatch clock.
/// </param>
public sealed record RestartContents(
    IReadOnlyList<MonitorSample> Samples,
    UsageLedgerState? Usage,
    long LiveOffset = 0)
{
    public InvestigationHistory? Investigation { get; init; }
}

/// <summary>
/// Saves history across an in-app update restart, in the update's transaction directory, and reads it back.
/// </summary>
/// <remarks>
/// The file is a header, a usage-ledger chunk, sample chunks newest first, optional investigation chunks newest
/// first, and a fixed-size trailer. Every chunk is
/// framed as kind, length and CRC-32 of its Deflate-compressed payload, and carries its own strings, so each one
/// can be checked and read alone: a save stopped at its deadline or a damaged chunk only costs the older history.
/// Samples keep their monotonic timestamps, which stay valid because the update handshake guarantees the same
/// boot; see docs/design/UPDATE-RESTART-HISTORY.md.
/// </remarks>
public static partial class RestartHistory
{
    public const string FileName = "restart-history.bin";
    public const string NormalFileName = "history.bin";
    private const string NormalToken = "normal-exit";
    public const int FormatVersion = 9;

    // Added to the app-window byte from version 8, so a frozen app takes no extra space.
    private const int NotRespondingFlag = 4;
    public const int ChunkSamples = 60;
    private const int MaximumLogicalProcessors = 64;
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(1.5);
    public const double StopChunksAfterSeconds = 1.2;
    public const double MaxAgeSeconds = 300;
    public const double ClockToleranceSeconds = 2;

    private const byte LedgerChunk = 1;
    private const byte SampleChunk = 2;
    private const byte InvestigationChunk = 3;
    private const int TrailerLength = 12;
    private const int FrameLength = 9;
    private static readonly byte[] HeaderMagic = [.. "WMRH"u8];
    private static readonly byte[] TrailerMagic = [.. "WMRT"u8];
    private static readonly JsonSerializerOptions BoundedInvestigationJson = CreateBoundedInvestigationJson();

    private static JsonSerializerOptions CreateBoundedInvestigationJson()
    {
        var options = new JsonSerializerOptions(InvestigationHistory.Json);
        options.Converters.Add(new BoundedArrayJsonConverter<InvestigationHistory.Frame?>(ChunkSamples));
        return options;
    }

    /// <summary>
    /// Write history newest first until <see cref="StopChunksAfterSeconds"/>, then move the file into place only
    /// if the whole save finished within <see cref="Budget"/>. Never throws.
    /// </summary>
    /// <param name="path">Final history file path.</param>
    /// <param name="token">Session token used to identify the saved history.</param>
    /// <param name="appVersion">Version that wrote the history.</param>
    /// <param name="samples">Samples to save, newest chunks first.</param>
    /// <param name="usage">Usage totals to restore with the samples.</param>
    /// <param name="clock">Clock used to enforce the save deadline.</param>
    /// <param name="createTemporary">Opens the temporary file; tests pass a slow stream.</param>
    /// <param name="maxBytes">Maximum encoded history size, including its header.</param>
    /// <param name="investigation">Optional investigation data to restore with the history.</param>
    /// <returns>Whether the final file now exists.</returns>
    public static bool Save(string path, string token, string appVersion, IReadOnlyList<MonitorSample> samples,
        UsageLedgerState? usage, RestartClock clock, Func<string, Stream>? createTemporary = null,
        long maxBytes = long.MaxValue, InvestigationHistory? investigation = null)
    {
        return Save(path, token, appVersion, samples, usage, clock, createTemporary, maxBytes, investigation, false, null);
    }

    private static bool Save(string path, string token, string appVersion, IReadOnlyList<MonitorSample> samples,
        UsageLedgerState? usage, RestartClock clock, Func<string, Stream>? createTemporary, long maxBytes,
        InvestigationHistory? investigation, bool keepNewestThatFit, SavedChunks? reuse)
    {
        if (HasUnsupportedMetadata(samples, usage)) return false;
        var start = clock.Timestamp();
        var directory = Path.GetDirectoryName(path) ?? ".";
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = (createTemporary ?? CreateTemporary)(temporary))
            {
                WriteHistory(stream, path, token, appVersion, samples, usage, clock, start, maxBytes, investigation,
                    keepNewestThatFit, reuse);
            }

            reuse?.End();

            if (clock.SecondsSince(start) > Budget.TotalSeconds)
            {
                Trace.TraceWarning("WinMon restart history missed its deadline and was discarded.");
                TryDelete(temporary);
                return false;
            }

            File.Move(temporary, path, true);
            reuse?.Commit();
            return true;
        }
        catch (Exception ex)
        {
            reuse?.End();
            Trace.TraceError("WinMon could not save restart history: {0}", ex);
            TryDelete(temporary);
            return false;
        }
    }

    private static void WriteHistory(Stream stream, string path, string token, string appVersion,
        IReadOnlyList<MonitorSample> samples,
        UsageLedgerState? usage, RestartClock clock, long start, long maxBytes, InvestigationHistory? investigation,
        bool keepNewestThatFit, SavedChunks? reuse)
    {
        var header = Header(token, appVersion, clock);
        reuse?.Begin(path, header);
        stream.Write(header);
        // Resource-only chunks carry no process inventory and need far less staging space.
        var compressionBufferBytes = samples.Count > 0 && samples.All(sample => sample.ResourceOnly)
            ? 4096 : CompressionBufferBytes;
        // The compressed chunk buffer grows to the largest chunk; keep it for the next minute's save.
        var buffer = Interlocked.Exchange(ref _spareChunkBuffer, null) ?? new MemoryStream();
        int chunks;
        try
        {
            TryWriteChunk(stream, buffer, LedgerChunk, writer => WriteUsage(writer, usage));
            chunks = 1 + WriteSampleChunks(stream, buffer, samples, clock, start, maxBytes, investigation,
                keepNewestThatFit, compressionBufferBytes, reuse);
        }
        finally
        {
            buffer.SetLength(0);
            if (buffer.Capacity <= MaximumSpareChunkBufferBytes) _spareChunkBuffer = buffer;
        }

        Span<byte> trailer = stackalloc byte[TrailerLength];
        TrailerMagic.CopyTo(trailer);
        BinaryPrimitives.WriteInt32LittleEndian(trailer[4..], chunks);
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[8..], Crc32.Compute(header));
        stream.Write(trailer);
        CheckSavedSize(stream, maxBytes);
        reuse?.Finish(stream.Position);
        if (stream is FileStream file) file.Flush(true);
        else stream.Flush();
    }

    private static int WriteSampleChunks(Stream stream, MemoryStream buffer, IReadOnlyList<MonitorSample> samples,
        RestartClock clock, long start, long maxBytes, InvestigationHistory? investigation, bool keepNewestThatFit,
        int compressionBufferBytes, SavedChunks? reuse)
    {
        var chunks = 0;
        // Full chunks keep their place between saves; only the ends hold fewer samples.
        var phase = reuse?.Phase(samples) ?? samples.Count % ChunkSamples;
        var saved = samples.Count;
        for (; saved > 0 && clock.SecondsSince(start) < StopChunksAfterSeconds;
             saved = ChunkStart(saved, phase))
        {
            var first = ChunkStart(saved, phase);
            var last = saved;
            if (!TryWriteSampleChunk(stream, buffer, SampleChunk, writer => WriteSamples(writer, samples, first, last),
                    maxBytes, keepNewestThatFit, compressionBufferBytes, reuse,
                    reuse is null ? null : SavedChunks.Describe(samples, first, last, null))) break;
            chunks++;
        }

        if (saved > 0)
            Trace.TraceWarning("WinMon history save left out the oldest {0} of {1} samples.", saved, samples.Count);

        // Investigation data is optional and several times larger, so it only gets the time and space samples leave.
        using var json = new JsonSegments();
        for (var end = samples.Count;
             investigation is not null && end > saved && clock.SecondsSince(start) < StopChunksAfterSeconds;
             end = ChunkStart(end, phase))
        {
            var first = ChunkStart(end, phase);
            var last = end;
            if (TryWriteSampleChunk(stream, buffer, InvestigationChunk,
                    writer => WriteInvestigation(writer, samples, first, last, investigation, json), maxBytes,
                    keepNewestThatFit, InvestigationBufferBytes, reuse,
                    reuse is null ? null : SavedChunks.Describe(samples, first, last, investigation)))
                chunks++;
        }

        if (keepNewestThatFit && chunks == 0 && samples.Count > 0)
            throw new InvalidDataException("No recent history chunk fits within the save limits.");
        return chunks;
    }

    private static int ChunkStart(int end, int phase)
    {
        return end <= phase ? 0 : end - 1 - (end - 1 - phase) % ChunkSamples;
    }

    private static bool TryWriteSampleChunk(Stream stream, MemoryStream buffer, byte kind, Action<BinaryWriter> write,
        long maxBytes, bool keepNewestThatFit, int compressionBufferBytes, SavedChunks? reuse,
        (SampleKey Key, int Shape)[]? content)
    {
        long? maximumEnd = keepNewestThatFit ? Math.Max(TrailerLength, maxBytes) - TrailerLength : null;
        if (reuse?.TryCopy(stream, kind, content!, maximumEnd ?? long.MaxValue) is { } copied) return copied;
        var written = TryWriteChunk(stream, buffer, kind, write, maximumEnd, compressionBufferBytes);
        reuse?.Add(stream, kind, content!, buffer.GetBuffer().AsSpan(0, (int)buffer.Length), written);
        if (!keepNewestThatFit) CheckSavedSize(stream, maxBytes);
        return written;
    }

    private static void WriteInvestigation(BinaryWriter writer, IReadOnlyList<MonitorSample> samples,
        int first, int last, InvestigationHistory investigation, JsonSegments json)
    {
        var frames = samples.Skip(first).Take(last - first).Select(investigation.Find).ToArray();
        json.Clear();
        using (var jsonWriter = new Utf8JsonWriter(json))
            JsonSerializer.Serialize(jsonWriter, frames, InvestigationHistory.Json);
        writer.Write(checked((int)json.Length));
        json.WriteTo(writer);
    }

    /// <summary>Serialized JSON held in pooled 64 KiB pieces.</summary>
    /// <remarks>One chunk's JSON can pass 48 MB; a single array for it went on the large object heap every save.</remarks>
    internal sealed class JsonSegments : IBufferWriter<byte>, IDisposable
    {
        private const int SegmentBytes = 64 * 1024;
        private readonly List<(byte[] Buffer, int Used)> _segments = [];

        internal long Length { get; private set; }

        public void Advance(int count)
        {
            var (buffer, used) = _segments[^1];
            if (count < 0 || used + count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
            _segments[^1] = (buffer, used + count);
            Length += count;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            var (buffer, used) = Reserve(sizeHint);
            return buffer.AsMemory(used);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            var (buffer, used) = Reserve(sizeHint);
            return buffer.AsSpan(used);
        }

        internal void WriteTo(BinaryWriter writer)
        {
            foreach (var (buffer, used) in _segments) writer.Write(buffer.AsSpan(0, used));
        }

        internal void Clear()
        {
            foreach (var (buffer, _) in _segments) ArrayPool<byte>.Shared.Return(buffer);
            _segments.Clear();
            Length = 0;
        }

        public void Dispose() => Clear();

        private (byte[] Buffer, int Used) Reserve(int sizeHint)
        {
            var needed = Math.Max(sizeHint, 1);
            if (_segments.Count > 0 && _segments[^1].Buffer.Length - _segments[^1].Used >= needed) return _segments[^1];
            _segments.Add((ArrayPool<byte>.Shared.Rent(Math.Max(needed, SegmentBytes)), 0));
            return _segments[^1];
        }
    }

    private static void CheckSavedSize(Stream stream, long maxBytes)
    {
        if (stream.Position > maxBytes) throw new InvalidDataException("History exceeds the file size limit.");
    }

    // Restart formats carry Windows FILETIME identities; reject portable metadata before clocks or file creation.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasUnsupportedMetadata(IReadOnlyList<MonitorSample> samples, UsageLedgerState? usage)
    {
        return samples.Any(sample => sample.IndependentProcessReadings || sample.Processes.Any(process =>
                   process.LifetimeDomain != ProcessLifetimeIdentity.WindowsFileTime || !process.CpuAvailable ||
                   process.StartedAtUtc is not null)) ||
               (usage is not null && (usage.IdentityPolicyId != ProcessIdentityPolicy.Windows.Id ||
                                      usage.Lifetimes.Any(lifetime =>
                                          lifetime.LifetimeDomain != ProcessLifetimeIdentity.WindowsFileTime)));
    }

    /// <summary>Save the current retention window for an ordinary exit, without carrying Usage totals.</summary>
    public static bool SaveNormal(string path, string appVersion, IReadOnlyList<MonitorSample> samples,
        RestartClock clock, InvestigationHistory? investigation = null)
    {
        return SaveNormal(path, appVersion, samples, clock, investigation, 64L * 1024 * 1024);
    }

    /// <summary>Save the current retention window, copying chunks that have not changed since the last save.</summary>
    internal static bool SaveNormal(string path, string appVersion, IReadOnlyList<MonitorSample> samples,
        RestartClock clock, InvestigationHistory? investigation, SavedChunks reuse)
    {
        return SaveNormal(path, appVersion, samples, clock, investigation, 64L * 1024 * 1024, reuse);
    }

    internal static bool SaveNormal(string path, string appVersion, IReadOnlyList<MonitorSample> samples,
        RestartClock clock, InvestigationHistory? investigation, long maxBytes, SavedChunks? reuse = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
            return Save(path, NormalToken, appVersion, samples, null, clock, null, maxBytes, investigation, true,
                reuse);
        }
        catch (Exception ex)
        {
            Trace.TraceError("WinMon could not save normal history: {0}", ex);
            return false;
        }
    }

    /// <summary>Restore recent samples onto this process's clock, including after a reboot.</summary>
    /// <returns>Restored samples and the offset to apply to subsequent live samples.</returns>
    public static (IReadOnlyList<MonitorSample> Samples, long LiveOffset, InvestigationHistory? Investigation)?
        ReadNormal(
            string path, RestartClock clock, DateTimeOffset now, int retentionSeconds)
    {
        return ReadNormal(path, clock, now, retentionSeconds, true);
    }

    /// <summary>Restore a desktop checkpoint while retaining the last valid file for another restart.</summary>
    public static (IReadOnlyList<MonitorSample> Samples, long LiveOffset, InvestigationHistory? Investigation)?
        ReadNormalCheckpoint(
            string path, RestartClock clock, DateTimeOffset now, int retentionSeconds)
    {
        DeleteTemporaries(path);
        return ReadNormal(path, clock, now, retentionSeconds, false);
    }

    /// <summary>Read a normal-exit snapshot. A read-only caller leaves both the snapshot and temporary files intact.</summary>
    public static (IReadOnlyList<MonitorSample> Samples, long LiveOffset, InvestigationHistory? Investigation)?
        ReadNormal(
            string path, RestartClock clock, DateTimeOffset now, int retentionSeconds, bool consume)
    {
        if (consume) DeleteTemporaries(path);
        try
        {
            var sharing = consume ? FileShare.Read : FileShare.Read | FileShare.Delete;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, sharing, 1 << 16);
            return ReadNormal(stream, clock, now, retentionSeconds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException
                                       or ArgumentException)
        {
            Trace.TraceWarning("WinMon could not restore normal history: {0}", ex.Message);
            return null;
        }
        finally
        {
            if (consume) TryDelete(path);
        }
    }

    /// <summary>Restore recent observations from a caller-owned normal-exit snapshot stream.</summary>
    public static (IReadOnlyList<MonitorSample> Samples, long LiveOffset, InvestigationHistory? Investigation)?
        ReadNormal(
            Stream stream, RestartClock clock, DateTimeOffset now, int retentionSeconds)
    {
        var contents = ReadNormalArchive(stream, clock);
        return contents is null || contents.Samples.Count == 0
            ? null
            : RebaseNormalHistory(contents, clock, now, retentionSeconds);
    }

    /// <summary>Read a bounded normal-exit snapshot with its original observation timestamps.</summary>
    public static RestartContents? ReadNormalArchive(Stream stream, RestartClock clock)
    {
        return !stream.CanSeek || stream.Length > 64L * 1024 * 1024 ? null : Read(stream, NormalToken, clock, false);
    }

    private static (IReadOnlyList<MonitorSample> Samples, long LiveOffset, InvestigationHistory? Investigation)?
        RebaseNormalHistory(
            RestartContents contents, RestartClock clock, DateTimeOffset now, int retentionSeconds)
    {
        var newest = contents.Samples[^1];
        var elapsed = (now - newest.Timestamp).TotalSeconds;
        if (elapsed < -2 || elapsed >= retentionSeconds || newest.MonotonicTimestamp <= 0) return null;
        var liveOffset = Math.Max(0L, checked((long)(retentionSeconds + 1) * clock.Frequency - clock.Timestamp()));
        var targetNewest = checked(clock.Timestamp() + liveOffset - (long)(elapsed * clock.Frequency));
        var shift = checked(targetNewest - newest.MonotonicTimestamp);
        var samples = ShiftNormalSamples(contents.Samples, now, retentionSeconds, shift);
        if (samples.Length == 0 || samples[0].MonotonicTimestamp <= 0) return null;
        return (samples, liveOffset, contents.Investigation?.Rebase(samples));
    }

    private static MonitorSample[] ShiftNormalSamples(IReadOnlyList<MonitorSample> samples, DateTimeOffset now,
        int retentionSeconds, long shift)
    {
        var cutoff = now.AddSeconds(-retentionSeconds);
        return samples.Where(sample => sample.Timestamp >= cutoff && sample.Timestamp <= now.AddSeconds(2))
            .Select(sample => sample with { MonotonicTimestamp = checked(sample.MonotonicTimestamp + shift) })
            .ToArray();
    }

    public static void DeleteNormal(string path)
    {
        DeleteTemporaries(path);
        TryDelete(path);
    }

    /// <summary>
    /// Remove temporary files left when a session-end save outlived its wait and the process ended mid-write.
    /// A temporary file still open for writing cannot be deleted.
    /// </summary>
    private static void DeleteTemporaries(string path)
    {
        try
        {
            foreach (var temporary in Directory.EnumerateFiles(Path.GetDirectoryName(path) ?? ".",
                         $".{Path.GetFileName(path)}.*.tmp"))
                TryDelete(temporary);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("WinMon could not clean up history temporary files: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Read a restart file within <see cref="Budget"/> and delete it, whatever the outcome. Never throws.
    /// </summary>
    /// <returns>The valid newest history, or null when the file is missing or fails the header or trailer checks.</returns>
    public static RestartContents? Read(string path, string token, RestartClock clock)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            return Read(stream, token, clock);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex)
        {
            Trace.TraceError("WinMon could not read restart history: {0}", ex);
            return null;
        }
        finally
        {
            TryDelete(path);
        }
    }

    public static RestartContents? Read(Stream stream, string token, RestartClock clock,
        bool validateRestart = true) => ReadCore(stream, token, clock, validateRestart, false, out _);

    /// <summary>Read only checkpoint samples for telemetry queries. Skip optional investigation payloads.</summary>
    public static RestartContents? ReadNormalSamples(Stream stream, RestartClock clock, out int format) =>
        ReadNormalSamples(stream, clock, out format, null);

    /// <summary>Keep the full timeline for coverage, with process lists only on the requested page.</summary>
    public static RestartContents? ReadNormalPage(Stream stream, RestartClock clock, out int format,
        DateTimeOffset start, DateTimeOffset end, int offset, int limit, bool resourceOnly = false)
    {
        if (offset < 0 || limit is < 1 or > DetailedHistoryQuery.MaximumLimit)
            throw new ArgumentOutOfRangeException(offset < 0 ? nameof(offset) : nameof(limit));
        return ReadNormalSamples(stream, clock, out format, new ProcessPage(start, end, offset, limit, resourceOnly));
    }

    private sealed record ProcessPage(DateTimeOffset Start, DateTimeOffset End, int Offset, int Limit, bool ResourceOnly);

    private static RestartContents? ReadNormalSamples(Stream stream, RestartClock clock, out int format, ProcessPage? page)
    {
        format = 0;
        return !stream.CanSeek || stream.Length > 64L * 1024 * 1024
            ? null : ReadCore(stream, NormalToken, clock, false, true, out format, page);
    }

    private static RestartContents? ReadCore(Stream stream, string token, RestartClock clock,
        bool validateRestart, bool samplesOnly, out int version, ProcessPage? page = null)
    {
        version = 0;
        var start = clock.Timestamp();
        if (!stream.CanSeek || stream.Length < HeaderMagic.Length + TrailerLength) return null;
        if (!TryReadHeader(stream, token, clock, validateRestart, out version, out var savedTimestamp,
                out var headerLength) ||
            !TryReadTrailer(stream, headerLength, out var count)) return null;
        return ReadContents(stream, clock, start, headerLength, savedTimestamp, version, count, samplesOnly, page);
    }

    private static bool TryReadHeader(Stream stream, string token, RestartClock clock, bool validateRestart,
        out int version, out long savedTimestamp, out long headerLength)
    {
        savedTimestamp = headerLength = 0;
        using var reader = new BinaryReader(stream, Encoding.UTF8, true);
        if (!TryReadIdentity(reader, token, out version) ||
            !TryReadClock(reader, clock, validateRestart, out savedTimestamp)) return false;
        headerLength = stream.Position;
        return true;
    }

    private static bool TryReadIdentity(BinaryReader reader, string token, out int version)
    {
        version = 0;
        if (!reader.ReadBytes(HeaderMagic.Length).AsSpan().SequenceEqual(HeaderMagic)) return false;
        version = reader.ReadInt32();
        if (version is < 1 or > FormatVersion)
        {
            Reject("an unknown format version");
            return false;
        }

        try
        {
            _ = reader.ReadString();
            if (reader.ReadString() == token) return true;
            Reject("another update's token");
        }
        catch (FormatException)
        {
            // The header is read before the trailer CRC, so a damaged string length is a corrupt file, not a bug.
            Reject("a damaged header");
        }

        return false;
    }

    private static bool TryReadClock(BinaryReader reader, RestartClock clock, bool validateRestart,
        out long savedTimestamp)
    {
        var frequency = reader.ReadInt64();
        savedTimestamp = reader.ReadInt64();
        var savedTickCount = reader.ReadInt64();
        if (frequency != clock.Frequency)
        {
            Reject("a different timer frequency");
            return false;
        }

        var timerSeconds = (clock.Timestamp() - savedTimestamp) / (double)frequency;
        var tickSeconds = (clock.TickCount() - savedTickCount) / 1000d;
        if (validateRestart && !MatchingRecentClocks(timerSeconds, tickSeconds))
        {
            Reject("monotonic clocks that do not match a recent restart");
            return false;
        }

        return true;
    }

    private static bool MatchingRecentClocks(double timerSeconds, double tickSeconds)
    {
        return !(timerSeconds is < 0 or > MaxAgeSeconds || tickSeconds is < 0 or > MaxAgeSeconds ||
                 Math.Abs(timerSeconds - tickSeconds) > ClockToleranceSeconds);
    }

    private static bool TryReadTrailer(Stream stream, long headerLength, out int count)
    {
        count = 0;
        var header = new byte[headerLength];
        stream.Position = 0;
        stream.ReadExactly(header);
        if (stream.Length < headerLength + TrailerLength) return false;
        Span<byte> trailer = stackalloc byte[TrailerLength];
        stream.Position = stream.Length - TrailerLength;
        stream.ReadExactly(trailer);
        if (!trailer[..4].SequenceEqual(TrailerMagic) ||
            BinaryPrimitives.ReadUInt32LittleEndian(trailer[8..]) != Crc32.Compute(header))
        {
            Reject("an unfinished save");
            return false;
        }

        count = BinaryPrimitives.ReadInt32LittleEndian(trailer[4..]);
        return true;
    }

    private static RestartContents ReadContents(Stream stream, RestartClock clock, long start, long headerLength,
        long savedTimestamp, int version, int count, bool samplesOnly, ProcessPage? page)
    {
        var end = stream.Length - TrailerLength;
        stream.Position = headerLength;
        UsageLedgerState? usage = null;
        var chunks = new List<List<MonitorSample>>();
        var investigationPayloads = new List<byte[]>();
        List<long>? positions = page is { ResourceOnly: false } ? [] : null;
        Func<int, bool>? retain = page is null ? null : static _ => false;
        Func<BinaryReader, List<MonitorSample>> readSamples = reader => ReadSamples(reader, version, retain);
        Span<byte> frame = stackalloc byte[FrameLength];
        for (var i = 0; i < count && clock.SecondsSince(start) < Budget.TotalSeconds; i++)
        {
            var position = stream.Position;
            if (!TryReadChunk(stream, end, frame, samplesOnly, out var chunk) ||
                !AppendChunk(chunk, readSamples, chunks, ref usage, investigationPayloads))
                break;

            if (chunk.Kind == SampleChunk) positions?.Add(position);
        }

        if (page is not null && positions is not null)
            RestorePageProcesses(stream, end, version, chunks, positions, page);

        // Investigation chunks are most of the read and independent of each other. Parse them in parallel, newest
        // first, starting none past the budget; at most four at once bounds their decompressed JSON buffers.
        var parsed = new InvestigationHistory.Frame?[]?[investigationPayloads.Count];
        Parallel.For(0, parsed.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) },
            index =>
            {
                if (clock.SecondsSince(start) < Budget.TotalSeconds)
                    parsed[index] = TryParse(investigationPayloads[index], ReadInvestigation);
            });
        var investigation = parsed.SelectMany(frames => frames?.OfType<InvestigationHistory.Frame>() ?? []).ToList();

        chunks.Reverse();
        MonitorSample[] restored = [.. chunks.SelectMany(chunk => chunk)];
        // Same boot, so unshifted samples all predate the save; any lead over it is the saver's history offset.
        var liveOffset = restored.Length == 0 ? 0 : Math.Max(0, restored[^1].MonotonicTimestamp - savedTimestamp);
        return new RestartContents(restored, usage, liveOffset)
            { Investigation = new InvestigationHistory(investigation) };
    }

    // Checkpoints store newest chunks first. Only after validating the chain do we know
    // the oldest retained observation and hence the exact ascending page offsets.
    private static void RestorePageProcesses(Stream stream, long end, int version,
        List<List<MonitorSample>> chunks, List<long> positions, ProcessPage page)
    {
        Span<byte> frame = stackalloc byte[FrameLength];
        var skip = page.Offset;
        var remaining = page.Limit;
        for (var i = chunks.Count - 1; i >= 0 && remaining > 0; i--)
        {
            var samples = chunks[i];
            var selected = new List<int>();
            for (var j = 0; j < samples.Count && remaining > 0; j++)
            {
                var time = samples[j].Timestamp;
                if (time < page.Start || time >= page.End) continue;
                if (skip > 0)
                {
                    skip--;
                    continue;
                }
                selected.Add(j);
                remaining--;
            }

            if (selected.Count == 0) continue;
            stream.Position = positions[i];
            if (!TryReadChunk(stream, end, frame, true, out var chunk) || !chunk.Valid || chunk.Kind != SampleChunk ||
                TryParse(chunk.Payload, reader => ReadSamples(reader, version, selected.Contains)) is not { } decoded ||
                decoded.Count != samples.Count)
                throw new InvalidDataException("Checkpoint changed while reading a page.");
            foreach (var index in selected) samples[index] = decoded[index];
        }
    }

    private readonly record struct ReadChunk(byte Kind, byte[] Payload, bool Valid);

    private static bool TryReadChunk(Stream stream, long end, Span<byte> frame, bool samplesOnly, out ReadChunk chunk)
    {
        chunk = default;
        if (end - stream.Position < FrameLength) return false;
        stream.ReadExactly(frame);
        var kind = frame[0];
        var length = BinaryPrimitives.ReadInt32LittleEndian(frame[1..]);
        var crc = BinaryPrimitives.ReadUInt32LittleEndian(frame[5..]);
        if (length < 0 || length > end - stream.Position) return false;
        if (samplesOnly && kind is InvestigationChunk or LedgerChunk)
        {
            stream.Seek(length, SeekOrigin.Current);
            chunk = new ReadChunk(kind, [], false);
            return true;
        }
        var payload = new byte[length];
        stream.ReadExactly(payload);
        chunk = new ReadChunk(kind, payload, Crc32.Compute(payload) == crc);
        return true;
    }

    private static bool AppendChunk(ReadChunk chunk, Func<BinaryReader, List<MonitorSample>> readSamples,
        List<List<MonitorSample>> chunks,
        ref UsageLedgerState? usage, List<byte[]> investigation)
    {
        // Optional metadata failures do not stop the sample chain that follows them.
        if (chunk.Kind == LedgerChunk)
        {
            if (chunk.Valid) usage = TryParse(chunk.Payload, ReadUsage);
            return true;
        }

        if (chunk.Kind == InvestigationChunk)
        {
            if (chunk.Valid) investigation.Add(chunk.Payload);
            return true;
        }

        if (chunk.Kind != SampleChunk || !chunk.Valid ||
            TryParse(chunk.Payload, readSamples) is not { } samples) return false;
        chunks.Add(samples);
        return true;
    }

    internal static InvestigationHistory.Frame?[] ReadInvestigation(BinaryReader reader)
    {
        var jsonLength = reader.ReadInt32();
        if (jsonLength is < 0 or > 64 * 1024 * 1024)
            throw new InvalidDataException("Investigation chunk exceeds the size limit.");
        var decoded = JsonSerializer.Deserialize<InvestigationHistory.Frame?[]>(reader.ReadBytes(jsonLength),
            BoundedInvestigationJson);
        if (decoded is null || decoded.Length > ChunkSamples ||
            decoded.OfType<InvestigationHistory.Frame>().Any(frame => !InvestigationHistory.Valid(frame)))
            throw new InvalidDataException("Invalid investigation observations.");
        return decoded;
    }

    private static RestartContents? Reject(string reason)
    {
        Trace.TraceWarning("WinMon discarded restart history with {0}.", reason);
        return null;
    }

    private static Stream CreateTemporary(string path)
    {
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
    }

    private static byte[] Header(string token, string appVersion, RestartClock clock)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, true))
        {
            writer.Write(HeaderMagic);
            writer.Write(FormatVersion);
            writer.Write(appVersion);
            writer.Write(token);
            writer.Write(clock.Frequency);
            writer.Write(clock.Timestamp());
            writer.Write(clock.TickCount());
        }

        return buffer.ToArray();
    }

    // Fields are a few bytes each; unbuffered, every one is a separate locked call into the compressor.
    private const int CompressionBufferBytes = 64 * 1024;

    private const int MaximumSpareChunkBufferBytes = 16 * 1024 * 1024;
    private static MemoryStream? _spareChunkBuffer;

    // Investigation JSON arrives in 64 KiB pieces that bypass the buffer; only its length prefix is buffered.
    private const int InvestigationBufferBytes = 256;

    private static bool TryWriteChunk(Stream stream, MemoryStream buffer, byte kind, Action<BinaryWriter> body,
        long? maximumEnd = null, int compressionBufferBytes = CompressionBufferBytes)
    {
        buffer.SetLength(0);
        using (var deflate = new DeflateStream(buffer, CompressionLevel.Fastest, true))
        using (var buffered = new BufferedStream(deflate, compressionBufferBytes))
        using (var writer = new BinaryWriter(buffered, Encoding.UTF8, true))
        {
            body(writer);
        }

        if (maximumEnd is { } end && stream.Position > end - buffer.Length - FrameLength) return false;
        var payload = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        WriteFrame(stream, kind, payload, Crc32.Compute(payload));
        return true;
    }

    private static T? TryParse<T>(byte[] payload, Func<BinaryReader, T> read) where T : class?
    {
        try
        {
            using var deflate = new DeflateStream(new MemoryStream(payload), CompressionMode.Decompress);
            using var buffered = new BufferedStream(deflate, CompressionBufferBytes);
            using var reader = new BinaryReader(buffered, Encoding.UTF8);
            return read(reader);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or
                                       FormatException or OverflowException or IndexOutOfRangeException or JsonException
                                       or
                                       KeyNotFoundException or InvalidOperationException)
        {
            Trace.TraceWarning("WinMon restart history chunk could not be parsed: {0}", ex.Message);
            return null;
        }
    }

    private static void WriteSamples(BinaryWriter writer, IReadOnlyList<MonitorSample> samples, int first, int end)
    {
        var strings = new Dictionary<string, int>(StringComparer.Ordinal);
        var table = new List<string>();

        for (var i = first; i < end; i++)
            foreach (var process in samples[i].Processes)
            {
                Add(process.Name);
                Add(process.ImagePath);
                Add(process.AppName);
                Add(process.ProductName);
                Add(process.Publisher);
                Add(process.FileVersion);
                Add(process.ProductVersion);
                Add(process.GpuEngine);
                Add(process.GpuId);
            }

        writer.Write(table.Count);
        foreach (var value in table) writer.Write(value);
        writer.Write(end - first);
        for (var i = first; i < end; i++) WriteSample(writer, samples[i], strings);
        return;

        void Add(string value)
        {
            if (strings.TryAdd(value, table.Count)) table.Add(value);
        }
    }

    private static List<MonitorSample> ReadSamples(BinaryReader reader, int version, Func<int, bool>? retain)
    {
        var table = new string[Count(reader)];
        for (var i = 0; i < table.Length; i++) table[i] = reader.ReadString();
        var count = Count(reader);
        var samples = new List<MonitorSample>(count);
        for (var i = 0; i < count; i++) samples.Add(ReadSample(reader, table, version, retain?.Invoke(i) ?? true));
        return samples;
    }

    private static void WriteSample(BinaryWriter writer, MonitorSample sample, Dictionary<string, int> strings)
    {
        WriteTime(writer, sample.Timestamp);
        Write(writer, sample.TotalCpuPercent);
        writer.Write(sample.UnavailableProcesses);
        writer.Write(sample.IsGap);
        writer.Write(sample.MonotonicTimestamp);
        writer.Write(sample.CompactedProcesses);
        writer.Write(sample.IntervalSeconds);
        writer.Write(sample.IntervalCpuTicks);
        writer.Write(sample.ResourceOnly);
        writer.Write(sample.LogicalProcessorPercents is not null);
        if (sample.LogicalProcessorPercents is { } logicalProcessorPercents)
        {
            writer.Write(logicalProcessorPercents.Count);
            foreach (var percent in logicalProcessorPercents) Write(writer, percent);
        }

        WriteResources(writer, sample.Resources);
        writer.Write(sample.Processes.Count);
        foreach (var process in sample.Processes)
        {
            writer.Write(process.ProcessId);
            writer.Write(process.CreationTicks);
            writer.Write(strings[process.Name]);
            writer.Write(process.CpuPercent);
            Write(writer, process.WorkingSetBytes);
            Write(writer, process.IoBytesPerSecond);
            writer.Write(process.ParentProcessId);
            Write(writer, process.ThreadCount);
            Write(writer, process.HandleCount);
            Write(writer, process.GpuPercent);
            writer.Write(strings[process.GpuEngine]);
            writer.Write(strings[process.GpuId]);
            Write(writer, process.PrivateBytes);
            Write(writer, process.GpuMemoryBytes);
            writer.Write(strings[process.ImagePath]);
            writer.Write(strings[process.AppName]);
            writer.Write(strings[process.ProductName]);
            writer.Write(strings[process.Publisher]);
            writer.Write(strings[process.FileVersion]);
            writer.Write(strings[process.ProductVersion]);
            var appWindow = process.HasAppWindow switch { null => 0, false => 1, true => 2 };
            writer.Write((byte)(process.NotResponding ? appWindow | NotRespondingFlag : appWindow));
            writer.Write(process.HasHadAppWindow);
            writer.Write(process.MemberCount);
            writer.Write(process.MemberIds.Count);
            foreach (var id in process.MemberIds) writer.Write(id);
        }
    }

    private static MonitorSample ReadSample(BinaryReader reader, string[] table, int version, bool retain)
    {
        var timestamp = ReadTime(reader);
        var total = ReadDouble(reader);
        var unavailable = reader.ReadInt32();
        var gap = reader.ReadBoolean();
        var monotonic = reader.ReadInt64();
        var compacted = reader.ReadInt32();
        var intervalSeconds = reader.ReadDouble();
        var intervalCpuTicks = reader.ReadInt64();
        var resourceOnly = version >= 7 && reader.ReadBoolean();
        var logicalProcessorPercents = ReadLogicalProcessors(reader, version);
        var resources = ReadResources(reader, version);
        var count = Count(reader);
        ProcessUsage[] processes = retain ? new ProcessUsage[count] : [];
        var notRespondingFlag = version >= 8 ? NotRespondingFlag : 0;
        for (var i = 0; i < count; i++)
        {
            int appWindow;
            var id = reader.ReadInt32();
            var creation = reader.ReadInt64();
            var name = table[reader.ReadInt32()];
            var cpu = reader.ReadDouble();
            var workingSet = ReadUInt64(reader);
            var io = ReadDouble(reader);
            var parentProcessId = reader.ReadInt32();
            var threadCount = ReadInt64(reader);
            var handleCount = ReadInt64(reader);
            var gpuPercent = ReadDouble(reader);
            var gpuEngine = table[reader.ReadInt32()];
            var gpuId = table[reader.ReadInt32()];
            var privateBytes = ReadUInt64(reader);
            var gpuMemoryBytes = version >= 9 ? ReadUInt64(reader) : null;
            var imagePath = table[reader.ReadInt32()];
            var appName = table[reader.ReadInt32()];
            var productName = table[reader.ReadInt32()];
            var publisher = table[reader.ReadInt32()];
            var fileVersion = version >= 2 ? table[reader.ReadInt32()] : "";
            var productVersion = version >= 2 ? table[reader.ReadInt32()] : "";
            bool? hasAppWindow = ((appWindow = reader.ReadByte()) & ~notRespondingFlag) switch
                {
                    0 => null, 1 => false, 2 => true, _ => throw new InvalidDataException("Bad app-window flag.")
                };
            var notResponding = (appWindow & notRespondingFlag) != 0;
            var hasHadAppWindow = reader.ReadBoolean();
            var memberCount = reader.ReadInt32();
            var memberIds = ReadIds(reader, retain);
            if (!retain) continue;
            processes[i] = new ProcessUsage(id, creation, name, cpu, workingSet, io)
            {
                ParentProcessId = parentProcessId,
                ThreadCount = threadCount,
                HandleCount = handleCount,
                GpuPercent = gpuPercent,
                GpuEngine = gpuEngine,
                GpuId = gpuId,
                PrivateBytes = privateBytes,
                GpuMemoryBytes = gpuMemoryBytes,
                ImagePath = imagePath,
                AppName = appName,
                ProductName = productName,
                Publisher = publisher,
                FileVersion = fileVersion,
                ProductVersion = productVersion,
                HasAppWindow = hasAppWindow,
                NotResponding = notResponding,
                HasHadAppWindow = hasHadAppWindow,
                MemberCount = memberCount,
                MemberIds = memberIds,
            };
        }

        return new MonitorSample(timestamp, total, processes, unavailable, gap, monotonic)
        {
            Resources = resources,
            CompactedProcesses = compacted,
            IntervalSeconds = intervalSeconds,
            IntervalCpuTicks = intervalCpuTicks,
            ResourceOnly = resourceOnly,
            LogicalProcessorPercents = logicalProcessorPercents
        };
    }

    private static IReadOnlyList<double?>? ReadLogicalProcessors(BinaryReader reader, int version)
    {
        if (version < 3 || !reader.ReadBoolean()) return null;
        var count = Count(reader);
        if (count > MaximumLogicalProcessors) throw new InvalidDataException("Too many logical processors.");
        var values = new double?[count];
        for (var i = 0; i < values.Length; i++) values[i] = ReadDouble(reader);
        return values;
    }

    private static int[] ReadIds(BinaryReader reader, bool retain)
    {
        var count = Count(reader);
        if (count == 0) return [];
        if (!retain)
        {
            for (var i = 0; i < count; i++) reader.ReadInt32();
            return [];
        }
        var ids = new int[count];
        for (var i = 0; i < ids.Length; i++) ids[i] = reader.ReadInt32();
        return ids;
    }

    // Field order is the format: adding a ResourceSample field means a new format version and fixture.
    private static void WriteResources(BinaryWriter writer, ResourceSample r)
    {
        Write(writer, r.CpuClockMhz);
        Write(writer, r.CpuKernelPercent);
        Write(writer, r.AvailableMemoryBytes);
        Write(writer, r.CommittedBytes);
        Write(writer, r.CommitLimitBytes);
        Write(writer, r.CachedBytes);
        Write(writer, r.PagingReadsPerSecond);
        Write(writer, r.StandbyBytes);
        Write(writer, r.ModifiedBytes);
        Write(writer, r.FreeBytes);
        Write(writer, r.CompressionStoreBytes);
        Write(writer, r.PagedPoolBytes);
        Write(writer, r.NonPagedPoolBytes);
        Write(writer, r.ProcessCount);
        Write(writer, r.ThreadCount);
        Write(writer, r.HandleCount);
        Write(writer, r.GpuPercent);
        writer.Write(r.GpuId);
        writer.Write(r.GpuEngine);
        Write(writer, r.GpuMemoryUsedBytes);
        Write(writer, r.GpuMemoryTotalBytes);
        Write(writer, r.GpuSharedMemoryUsedBytes);
        writer.Write(r.GpuName);
        Write(writer, r.TotalMemoryBytes);
        Write(writer, r.UsedMemoryBytes);
        writer.Write(r.DiskName);
        Write(writer, r.DiskActivePercent);
        Write(writer, r.DiskBytesPerSecond);
        Write(writer, r.DiskReadBytesPerSecond);
        Write(writer, r.DiskWriteBytesPerSecond);
        Write(writer, r.DiskResponseSeconds);
        Write(writer, r.DiskQueueLength);
        Write(writer, r.DiskFreeBytes);
        Write(writer, r.DiskTotalBytes);
        writer.Write(r.SecondaryDiskName);
        Write(writer, r.SecondaryDiskActivePercent);
        Write(writer, r.SecondaryDiskBytesPerSecond);
        Write(writer, r.SecondaryDiskReadBytesPerSecond);
        Write(writer, r.SecondaryDiskWriteBytesPerSecond);
        Write(writer, r.SecondaryDiskResponseSeconds);
        Write(writer, r.SecondaryDiskQueueLength);
        Write(writer, r.SecondaryDiskFreeBytes);
        Write(writer, r.SecondaryDiskTotalBytes);
        writer.Write(r.NetworkName);
        writer.Write(r.NetworkId);
        Write(writer, r.LinkBitsPerSecond);
        Write(writer, r.ReceiveBytesPerSecond);
        Write(writer, r.SendBytesPerSecond);
        Write(writer, r.ReceivedBytesSinceStart);
        Write(writer, r.SentBytesSinceStart);
        ThermalHistory.Write(writer, r);
        writer.Write(r.NetworkProbe is not null);
        if (r.NetworkProbe is { } probe)
        {
            if (!probe.IsValid()) throw new FormatException("Invalid network probe reading.");
            writer.Write(probe.Target);
            writer.Write((byte)probe.Outcome);
            Write(writer, probe.RoundTripMilliseconds);
        }
    }

    private static ResourceSample ReadResources(BinaryReader reader, int version)
    {
        var clock = ReadDouble(reader);
        var kernel = ReadDouble(reader);
        var available = ReadUInt64(reader);
        var committed = ReadUInt64(reader);
        var commitLimit = ReadUInt64(reader);
        var cached = ReadUInt64(reader);
        var paging = version >= 4 ? ReadPagingMemory(reader) : default;
        var resources = new ResourceSample
        {
            CpuClockMhz = clock,
            CpuKernelPercent = kernel,
            AvailableMemoryBytes = available,
            CommittedBytes = committed,
            CommitLimitBytes = commitLimit,
            CachedBytes = cached,
            PagingReadsPerSecond = paging.Reads,
            StandbyBytes = paging.Standby,
            ModifiedBytes = paging.Modified,
            FreeBytes = paging.Free,
            CompressionStoreBytes = paging.Compressed,
            PagedPoolBytes = ReadUInt64(reader),
            NonPagedPoolBytes = ReadUInt64(reader),
            ProcessCount = ReadUInt32(reader),
            ThreadCount = ReadUInt32(reader),
            HandleCount = ReadUInt32(reader),
            GpuPercent = ReadDouble(reader),
            GpuId = reader.ReadString(),
            GpuEngine = reader.ReadString(),
            GpuMemoryUsedBytes = ReadUInt64(reader),
            GpuMemoryTotalBytes = ReadUInt64(reader),
            GpuSharedMemoryUsedBytes = ReadUInt64(reader),
            GpuName = reader.ReadString(),
            TotalMemoryBytes = ReadUInt64(reader),
            UsedMemoryBytes = ReadUInt64(reader),
            DiskName = reader.ReadString(),
            DiskActivePercent = ReadDouble(reader),
            DiskBytesPerSecond = ReadDouble(reader),
            DiskReadBytesPerSecond = ReadDouble(reader),
            DiskWriteBytesPerSecond = ReadDouble(reader),
            DiskResponseSeconds = ReadDouble(reader),
            DiskQueueLength = ReadDouble(reader),
            DiskFreeBytes = ReadUInt64(reader),
            DiskTotalBytes = ReadUInt64(reader),
            SecondaryDiskName = reader.ReadString(),
            SecondaryDiskActivePercent = ReadDouble(reader),
            SecondaryDiskBytesPerSecond = ReadDouble(reader),
            SecondaryDiskReadBytesPerSecond = ReadDouble(reader),
            SecondaryDiskWriteBytesPerSecond = ReadDouble(reader),
            SecondaryDiskResponseSeconds = ReadDouble(reader),
            SecondaryDiskQueueLength = ReadDouble(reader),
            SecondaryDiskFreeBytes = ReadUInt64(reader),
            SecondaryDiskTotalBytes = ReadUInt64(reader),
            NetworkName = reader.ReadString(),
            NetworkId = reader.ReadString(),
            LinkBitsPerSecond = ReadInt64(reader),
            ReceiveBytesPerSecond = ReadDouble(reader),
            SendBytesPerSecond = ReadDouble(reader),
            ReceivedBytesSinceStart = ReadUInt64(reader),
            SentBytesSinceStart = ReadUInt64(reader)
        };
        if (resources.PagingReadsPerSecond is { } rate && (!double.IsFinite(rate) || rate < 0))
            throw new FormatException("Invalid paging-read rate.");
        if (version >= 5) resources = ThermalHistory.Read(reader, resources);
        if (version < 6 || !reader.ReadBoolean()) return resources;
        var probe = new NetworkProbeReading(reader.ReadString(), (NetworkProbeOutcome)reader.ReadByte(),
            ReadInt64(reader));
        if (!probe.IsValid()) throw new FormatException("Invalid network probe reading.");
        return resources with { NetworkProbe = probe };
    }

    private static (double? Reads, ulong? Standby, ulong? Modified, ulong? Free, ulong? Compressed) ReadPagingMemory(
        BinaryReader reader)
    {
        return (ReadDouble(reader), ReadUInt64(reader), ReadUInt64(reader), ReadUInt64(reader), ReadUInt64(reader));
    }

    private static void WriteUsage(BinaryWriter writer, UsageLedgerState? usage)
    {
        writer.Write(usage is not null);
        if (usage is null) return;
        WriteTime(writer, usage.Since);
        writer.Write(usage.MachineBusyTicks);
        writer.Write(usage.AttributedTicks);
        writer.Write(usage.Apps.Count);
        foreach (var app in usage.Apps)
        {
            writer.Write(app.Key);
            writer.Write(app.Name);
            writer.Write(app.ImagePath);
            writer.Write(app.AppName);
            writer.Write(app.Publisher);
            writer.Write(app.CpuTicks);
            writer.Write(app.IoBytes);
            Write(writer, app.GpuSeconds);
            writer.Write(app.IsApp);
            writer.Write(app.LastActive is not null);
            if (app.LastActive is { } key)
            {
                writer.Write(key.MonotonicTimestamp);
                WriteTime(writer, key.Timestamp);
            }

            writer.Write(app.Lifetimes);
        }

        writer.Write(usage.Lifetimes.Count);
        foreach (var lifetime in usage.Lifetimes)
        {
            writer.Write(lifetime.ProcessId);
            writer.Write(lifetime.CreationTicks);
            writer.Write(lifetime.App);
            writer.Write(lifetime.Absences);
        }
    }

    private static UsageLedgerState? ReadUsage(BinaryReader reader)
    {
        if (!reader.ReadBoolean()) return null;
        var since = ReadTime(reader);
        var busy = reader.ReadDouble();
        var attributed = reader.ReadDouble();
        var apps = new UsageAppState[Count(reader)];
        for (var i = 0; i < apps.Length; i++)
        {
            var key = reader.ReadString();
            var name = reader.ReadString();
            var imagePath = reader.ReadString();
            var appName = reader.ReadString();
            var publisher = reader.ReadString();
            var cpu = reader.ReadDouble();
            var io = reader.ReadDouble();
            var gpu = ReadDouble(reader);
            var isApp = reader.ReadBoolean();
            SampleKey? lastActive = reader.ReadBoolean() ? new SampleKey(reader.ReadInt64(), ReadTime(reader)) : null;
            apps[i] = new UsageAppState(key, name, imagePath, appName, publisher, cpu, io, gpu, isApp, lastActive,
                reader.ReadInt32());
        }

        var lifetimes = new UsageLifetimeState[Count(reader)];
        for (var i = 0; i < lifetimes.Length; i++)
        {
            lifetimes[i] = new UsageLifetimeState(reader.ReadInt32(), reader.ReadInt64(), reader.ReadInt32(),
                reader.ReadInt32());
            if ((uint)lifetimes[i].App >= (uint)apps.Length)
                throw new InvalidDataException("A lifetime refers to a missing app.");
        }

        return new UsageLedgerState(since, busy, attributed, apps, lifetimes);
    }

    // A corrupt count must fail the chunk rather than allocate gigabytes.
    private static int Count(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        return count is >= 0 and <= 10_000_000 ? count : throw new InvalidDataException("Bad count.");
    }

    private static void WriteTime(BinaryWriter writer, DateTimeOffset time)
    {
        writer.Write(time.UtcTicks);
        writer.Write((short)time.Offset.TotalMinutes);
    }

    private static DateTimeOffset ReadTime(BinaryReader reader)
    {
        var utc = new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero);
        return utc.ToOffset(TimeSpan.FromMinutes(reader.ReadInt16()));
    }

    private static void Write(BinaryWriter writer, double? value)
    {
        writer.Write(value.HasValue);
        if (value is { } number) writer.Write(number);
    }

    private static void Write(BinaryWriter writer, ulong? value)
    {
        writer.Write(value.HasValue);
        if (value is { } number) writer.Write(number);
    }

    private static void Write(BinaryWriter writer, long? value)
    {
        writer.Write(value.HasValue);
        if (value is { } number) writer.Write(number);
    }

    private static void Write(BinaryWriter writer, uint? value)
    {
        writer.Write(value.HasValue);
        if (value is { } number) writer.Write(number);
    }

    private static double? ReadDouble(BinaryReader reader)
    {
        return reader.ReadBoolean() ? reader.ReadDouble() : null;
    }

    private static ulong? ReadUInt64(BinaryReader reader)
    {
        return reader.ReadBoolean() ? reader.ReadUInt64() : null;
    }

    private static long? ReadInt64(BinaryReader reader)
    {
        return reader.ReadBoolean() ? reader.ReadInt64() : null;
    }

    private static uint? ReadUInt32(BinaryReader reader)
    {
        return reader.ReadBoolean() ? reader.ReadUInt32() : null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("WinMon could not delete {0}: {1}", path, ex.Message);
        }
    }

    /// <summary>CRC-32 (IEEE 802.3), so the format needs no package beyond the runtime.</summary>
    public static class Crc32
    {
        private static readonly uint[] Table =
        [
            .. Enumerable.Range(0, 256).Select(n =>
            {
                var c = (uint)n;
                for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                return c;
            })
        ];

        public static uint Compute(ReadOnlySpan<byte> data)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return ~crc;
        }
    }
}
