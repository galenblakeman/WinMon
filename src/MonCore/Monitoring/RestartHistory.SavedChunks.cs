using System.Buffers;
using System.Buffers.Binary;

namespace MonCore.Monitoring;

public static partial class RestartHistory
{
    /// <summary>
    /// Where the last save put each chunk, so the next save to the same path copies unchanged ones from that file.
    /// </summary>
    /// <remarks>
    /// Retained observations never change after recording, except that a budget can drop whole parts of one, so the
    /// sample key and the part sizes identify the content. Not thread-safe: callers run their saves one at a time.
    /// </remarks>
    internal sealed class SavedChunks
    {
        // Offset is -1 for a chunk that was encoded but did not fit the size limit.
        private sealed record Chunk((SampleKey Key, int Shape)[] Content, long Offset, int Length, uint Crc);

        private Dictionary<(byte Kind, SampleKey First), Chunk> _saved = [];
        private Dictionary<(byte Kind, SampleKey First), Chunk> _pending = [];
        private byte[] _header = [], _pendingHeader = [];
        private long _length, _pendingLength;
        private FileStream? _previous;

        /// <summary>Chunks the last save copied instead of encoding.</summary>
        internal int Copied { get; private set; }

        internal void Begin(string path, byte[] header)
        {
            _pending = [];
            _pendingHeader = header;
            Copied = 0;
            if (_saved.Count == 0) return;
            try
            {
                _previous = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var found = new byte[_header.Length];
                if (_previous.Length == _length && _previous.ReadAtLeast(found, found.Length, false) == found.Length &&
                    found.AsSpan().SequenceEqual(_header)) return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Cleared or replaced since the last save: encode everything again.
            }

            End();
            _saved = [];
        }

        internal void Finish(long length) => _pendingLength = length;

        /// <summary>Close the previous file, so the new one can replace it.</summary>
        internal void End()
        {
            _previous?.Dispose();
            _previous = null;
        }

        /// <summary>Adopt the new file's chunks once it is in place.</summary>
        internal void Commit() => (_saved, _header, _length) = (_pending, _pendingHeader, _pendingLength);

        /// <summary>Position of the 60-sample grid, kept from the last save so that full chunks stay the same.</summary>
        internal int Phase(IReadOnlyList<MonitorSample> samples)
        {
            for (var i = samples.Count - 1; i >= 0; i--)
                if (_saved.TryGetValue((SampleChunk, SampleKey.Of(samples[i])), out var chunk) &&
                    chunk.Content.Length == ChunkSamples)
                    return i % ChunkSamples;
            return samples.Count % ChunkSamples;
        }

        /// <summary>Copy a chunk from the previous file.</summary>
        /// <returns>True when copied, false when it cannot fit, or null when it must be encoded.</returns>
        internal bool? TryCopy(Stream stream, byte kind, (SampleKey Key, int Shape)[] content, long maximumEnd)
        {
            if (!_saved.TryGetValue((kind, content[0].Key), out var chunk) ||
                !chunk.Content.AsSpan().SequenceEqual(content)) return null;
            if (stream.Position > maximumEnd - chunk.Length - FrameLength)
            {
                _pending[(kind, content[0].Key)] = chunk with { Offset = -1 };
                return false;
            }

            if (chunk.Offset < 0 || _previous is null) return null;
            var buffer = ArrayPool<byte>.Shared.Rent(chunk.Length);
            try
            {
                var payload = buffer.AsSpan(0, chunk.Length);
                if (!TryRead(_previous, chunk, payload)) return null;
                _pending[(kind, content[0].Key)] = chunk with { Offset = stream.Position + FrameLength };
                WriteFrame(stream, kind, payload, chunk.Crc);
                Copied++;
                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        // A damaged or unreadable chunk is encoded again, so one bad read cannot stop every later save.
        private static bool TryRead(FileStream previous, Chunk chunk, Span<byte> payload)
        {
            try
            {
                previous.Position = chunk.Offset;
                return previous.ReadAtLeast(payload, payload.Length, false) == payload.Length &&
                       Crc32.Compute(payload) == chunk.Crc;
            }
            catch (IOException)
            {
                return false;
            }
        }

        internal void Add(Stream stream, byte kind, (SampleKey Key, int Shape)[] content, ReadOnlySpan<byte> payload,
            bool written)
        {
            _pending[(kind, content[0].Key)] = new Chunk(content, written ? stream.Position - payload.Length : -1,
                payload.Length, written ? Crc32.Compute(payload) : 0);
        }

        internal static (SampleKey Key, int Shape)[] Describe(IReadOnlyList<MonitorSample> samples, int first, int last,
            InvestigationHistory? investigation)
        {
            var content = new (SampleKey, int)[last - first];
            for (var i = first; i < last; i++)
                content[i - first] = (SampleKey.Of(samples[i]), investigation is null
                    ? HashCode.Combine(samples[i].Processes.Count, samples[i].CompactedProcesses)
                    : Shape(investigation.Find(samples[i])));
            return content;
        }

        private static int Shape(InvestigationHistory.Frame? frame)
        {
            if (frame is null) return 0;
            var network = HashCode.Combine(frame.Network?.Processes.Count ?? -1, frame.Network?.Flows.Count ?? -1,
                frame.Network?.Owners.Count ?? -1);
            return HashCode.Combine(frame.Services?.Count ?? -1, frame.ServicesAvailable,
                frame.Connections?.Connections.Count ?? -1, frame.Owners?.Count ?? -1, network,
                frame.Usage?.Observations.Length ?? -1);
        }
    }

    private static void WriteFrame(Stream stream, byte kind, ReadOnlySpan<byte> payload, uint crc)
    {
        Span<byte> frame = stackalloc byte[FrameLength];
        frame[0] = kind;
        BinaryPrimitives.WriteInt32LittleEndian(frame[1..], payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(frame[5..], crc);
        stream.Write(frame);
        stream.Write(payload);
    }
}
