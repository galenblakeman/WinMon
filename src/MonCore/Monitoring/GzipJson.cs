using System.IO.Compression;
using System.Text.Json;

namespace MonCore.Monitoring;

/// <summary>Reads and writes the size-bounded gzip JSON archives. Bad data always surfaces as <see cref="InvalidDataException"/>.</summary>
internal static class GzipJson
{
    internal static T Load<T>(string path, string name, long maximumFileBytes, long maximumDecodedBytes,
        JsonSerializerOptions? options = null, CancellationToken token = default)
    {
        using var file = Open(path, name, maximumFileBytes, FileOptions.None);
        using var compressed = new GZipStream(file, CompressionMode.Decompress);
        using var decoded = new BoundedStream(compressed, maximumDecodedBytes, DecodedLimit(name), token);
        try
        {
            return JsonSerializer.Deserialize<T>(decoded, options) ?? throw new InvalidDataException($"Empty {name}.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Invalid {name}.", error);
        }
    }

    internal static async Task<T> LoadAsync<T>(string path, string name, long maximumFileBytes, long maximumDecodedBytes,
        CancellationToken token = default, JsonSerializerOptions? options = null)
    {
        await using var file = Open(path, name, maximumFileBytes, FileOptions.Asynchronous);
        await using var compressed = new GZipStream(file, CompressionMode.Decompress);
        await using var decoded = new BoundedStream(compressed, maximumDecodedBytes, DecodedLimit(name), token);
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(decoded, options, token).ConfigureAwait(false)
                   ?? throw new InvalidDataException($"Empty {name}.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Invalid {name}.", error);
        }
    }

    internal static void Save<T>(string path, T value, string name, long maximumFileBytes, long maximumDecodedBytes,
        JsonSerializerOptions? options = null, bool overwrite = true, bool hidden = false)
    {
        AtomicFile.Write(path, file =>
        {
            using (var compressed = new GZipStream(file, CompressionLevel.Fastest, true))
            using (var decoded = new BoundedStream(compressed, maximumDecodedBytes, DecodedLimit(name)))
                JsonSerializer.Serialize(decoded, value, options);
            CheckFile(file, name, maximumFileBytes);
        }, overwrite, hidden);
    }

    internal static Task SaveAsync<T>(string path, T value, string name, long maximumFileBytes, long maximumDecodedBytes,
        CancellationToken token = default, Func<string, FileStream>? create = null)
    {
        return AtomicFile.WriteAsync(path, async file =>
        {
            await using (var compressed = new GZipStream(file, CompressionLevel.Fastest, true))
            await using (var decoded = new BoundedStream(compressed, maximumDecodedBytes, DecodedLimit(name)))
                await JsonSerializer.SerializeAsync(decoded, value, cancellationToken: token).ConfigureAwait(false);
            CheckFile(file, name, maximumFileBytes);
        }, token, create);
    }

    private static FileStream Open(string path, string name, long maximumFileBytes, FileOptions options)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, options);
        if (file.Length > 0 && file.Length <= maximumFileBytes) return file;
        file.Dispose();
        throw new InvalidDataException($"Invalid {name} size.");
    }

    private static void CheckFile(FileStream file, string name, long maximumFileBytes)
    {
        if (file.Length > maximumFileBytes) throw new InvalidDataException($"Saved {name} exceeds its file size limit.");
    }

    private static string DecodedLimit(string name) => $"Decoded {name} exceeds its size limit.";
}
