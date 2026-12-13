using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

[JsonSerializable(typeof(ResourceTrendArchiveState))]
internal sealed partial class ResourceTrendJson : JsonSerializerContext
{
    internal static async Task WriteAsync(Stream destination, ResourceTrendArchiveState state, CancellationToken token)
    {
        var buffer = new ArrayBufferWriter<byte>(64 * 1024);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteNumber(nameof(state.SchemaVersion), state.SchemaVersion);
        writer.WriteString(nameof(state.EndUtc), state.EndUtc);
        writer.WriteStartArray(nameof(state.Buckets));
        foreach (var bucket in state.Buckets)
        {
            token.ThrowIfCancellationRequested();
            if (ResourceTrendSnapshotEncoding.Encode(bucket) is { } encoded)
            {
                writer.WriteRawValue(encoded, skipInputValidation: true);
                writer.Flush();
            }
            else JsonSerializer.Serialize(writer, bucket, Default.ResourceTrendBucket);
            if (buffer.WrittenCount < 64 * 1024) continue;
            await destination.WriteAsync(buffer.WrittenMemory, token).ConfigureAwait(false);
            buffer.Clear();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        await destination.WriteAsync(buffer.WrittenMemory, token).ConfigureAwait(false);
    }
}
