using System.Buffers;
using System.Diagnostics;
using System.Text.Json;
using MonCore.Monitoring;

namespace MonCore.Ai;

/// <summary>A saved message as the history needs to see it. Hosts keep their own annotations alongside.</summary>
public interface IAiSavedMessage
{
    string Role { get; }
    string Content { get; }
    AiReplyOrigin? Origin { get; }
    /// <summary>Whether the host attached readings to the message. Only replies carry them.</summary>
    bool HasReadings { get; }
}

public sealed record AiSavedChat<TMessage>(Guid Id, DateTimeOffset Updated, AiProvider? Provider, TMessage[] Messages)
    where TMessage : class, IAiSavedMessage;

public sealed record AiSavedChatSummary(Guid Id, DateTimeOffset Updated, AiProvider? Provider, string Question,
    string? OriginProvider)
{
    public static AiSavedChatSummary From<TMessage>(AiSavedChat<TMessage> chat) where TMessage : class, IAiSavedMessage =>
        new(chat.Id, chat.Updated, chat.Provider, Limit(chat.Messages[0].Content, AiProviderClient.PromptLimit),
        chat.Messages[^1].Origin?.Provider is { } provider ? Limit(provider, 256) : null);

    private static string Limit(string value, int length) => value.Length <= length ? value : value[..length];
}

public sealed record AiChatListing(AiSavedChatSummary[] Chats, bool HasUnreadable, bool HasPreservedLegacy)
{
    public bool CanClear => Chats.Length > 0 || HasUnreadable || HasPreservedLegacy;
}

/// <summary>Saves each chat in its own bounded file beside <c>path</c>, keeping the most recent chats.</summary>
public sealed class AiChatHistory<TMessage>(string path, int maxSavedChats = AiChatHistory<TMessage>.MaxSavedChats)
    where TMessage : class, IAiSavedMessage
{
    public const int MaxSavedChats = 100;
    public const long MaximumChatBytes = 8 * 1024 * 1024;
    private const long MaximumLegacyBytes = 64 * 1024 * 1024;
    private const int SummaryPrefixBytes = 32 * 1024;

    private readonly object _gate = new();
    private readonly string _folder = Path.ChangeExtension(path, null);

    public Task<AiChatListing> ReadSummariesAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            var migrated = MigrateLegacyHistory();
            return ReadRecent(!migrated);
        }
    });

    public Task<AiSavedChat<TMessage>?> ReadChatAsync(Guid id) => Task.Run(() =>
    {
        lock (_gate) return TryReadChat(new FileInfo(ChatPath(id)));
    });

    public Task SaveAsync(AiSavedChat<TMessage> chat) => Task.Run(() =>
    {
        lock (_gate)
        {
            MigrateLegacyHistory();
            Write(chat);
            Prune();
        }
    });

    public Task<AiChatListing> DeleteAsync(Guid chatId) => Task.Run(() =>
    {
        lock (_gate)
        {
            var migrated = MigrateLegacyHistory();
            DeleteIfPresent(ChatPath(chatId) + ".tmp");
            DeleteIfPresent(ChatPath(chatId));
            return ReadRecent(!migrated);
        }
    });

    public Task ClearAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            DeleteIfPresent(path);
            DeleteIfPresent(path + ".tmp");
            foreach (var file in PreservedLegacyFiles()) file.Delete();
            foreach (var file in ChatFiles(".json").Concat(ChatFiles(".json.tmp"))) file.Delete();
        }
    });

    private static string FileName(Guid id) => id.ToString("N") + ".json";
    private string ChatPath(Guid id) => Path.Combine(_folder, FileName(id));

    private IEnumerable<FileInfo> ChatFiles(string suffix)
    {
        var folder = new DirectoryInfo(_folder);
        return folder.Exists
            ? folder.EnumerateFiles("*" + suffix).Where(file =>
                file.Name.EndsWith(suffix, StringComparison.Ordinal) &&
                Guid.TryParseExact(file.Name.AsSpan(0, file.Name.Length - suffix.Length), "N", out _))
            : [];
    }

    // The last-write time is set from Updated when the file is committed, so saving needs only file metadata.
    private FileInfo[] Prune()
    {
        var files = ChatFiles(".json").OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenBy(file => file.Name, StringComparer.Ordinal).ToArray();
        foreach (var file in files.Skip(maxSavedChats))
        {
            try { file.Delete(); }
            catch (Exception error) when (IsStorageError(error))
            {
                Trace.TraceWarning("Ask AI could not prune a saved chat: {0}", error.GetType().Name);
            }
        }
        return files.Take(maxSavedChats).ToArray();
    }

    private AiChatListing ReadRecent(bool unreadable)
    {
        var summaries = new List<AiSavedChatSummary>();
        foreach (var file in Prune())
        {
            if (TryReadSummary(file) is { } summary) summaries.Add(summary);
            else unreadable = true;
        }
        return new([.. summaries], unreadable, PreservedLegacyFiles().Any());
    }

    private void Write(AiSavedChat<TMessage> chat)
    {
        var destination = ChatPath(chat.Id);
        var temporary = destination + ".tmp";
        Directory.CreateDirectory(_folder);
        try
        {
            using (var stream = File.Create(temporary))
            {
                using var bounded = new BoundedStream(stream, MaximumChatBytes, "Saved chat exceeds its size limit.");
                // The bounded summary comes first so listing needs only a small prefix. Older readers ignore it.
                JsonSerializer.Serialize(bounded, new
                {
                    Summary = AiSavedChatSummary.From(chat), chat.Id, chat.Updated, chat.Provider, chat.Messages
                });
                stream.Flush(flushToDisk: true);
            }
            File.SetLastWriteTimeUtc(temporary, chat.Updated.UtcDateTime);
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private AiSavedChatSummary? TryReadSummary(FileInfo file)
    {
        try
        {
            AiSavedChat<TMessage>? previous;
            using (var stream = OpenBounded(file))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(SummaryPrefixBytes);
                try
                {
                    var count = stream.ReadAtLeast(buffer.AsSpan(0, SummaryPrefixBytes), SummaryPrefixBytes, false);
                    var reader = new Utf8JsonReader(buffer.AsSpan(0, count), count == stream.Length, default);
                    if (reader.Read() && reader.TokenType == JsonTokenType.StartObject && reader.Read() &&
                        reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("Summary"u8))
                    {
                        var summary = JsonSerializer.Deserialize<AiSavedChatSummary>(ref reader);
                        return ValidSummary(summary, file) ? summary : null;
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }

                // Upgrade the old one-chat format one file at a time, never holding all transcripts.
                stream.Position = 0;
                previous = JsonSerializer.Deserialize<AiSavedChat<TMessage>>(stream);
                if (!Valid(previous) || file.Name != FileName(previous.Id)) return null;
            }
            try { Write(previous); }
            catch (Exception error) when (IsStorageError(error))
            {
                Trace.TraceWarning("Ask AI could not upgrade a saved chat: {0}", error.GetType().Name);
            }
            return AiSavedChatSummary.From(previous);
        }
        catch (Exception error) when (IsStorageError(error))
        {
            Trace.TraceWarning("Ask AI skipped an unreadable saved chat: {0}", error.GetType().Name);
            return null;
        }
    }

    private static bool ValidSummary(AiSavedChatSummary? summary, FileInfo file) =>
        summary is { Id: var id, Question.Length: <= AiProviderClient.PromptLimit } && id != Guid.Empty &&
        file.Name == FileName(id) && (summary.Provider is null || Enum.IsDefined(summary.Provider.Value)) &&
        (summary.OriginProvider is null || summary.OriginProvider.Length <= 256);

    private static FileStream OpenBounded(FileInfo file)
    {
        var stream = file.OpenRead();
        if (stream.Length is > 0 and <= MaximumChatBytes) return stream;
        stream.Dispose();
        throw new InvalidDataException("Invalid saved chat size.");
    }

    // Leave a damaged or inaccessible chat on disk and keep the others available.
    private static AiSavedChat<TMessage>? TryReadChat(FileInfo file)
    {
        AiSavedChat<TMessage>? chat = null;
        try
        {
            using var stream = OpenBounded(file);
            chat = JsonSerializer.Deserialize<AiSavedChat<TMessage>>(stream);
        }
        catch (Exception error) when (IsStorageError(error)) { }
        if (Valid(chat) && file.Name == FileName(chat.Id)) return chat;
        Trace.TraceWarning("Ask AI skipped a damaged saved chat: {0}", file.Name);
        return null;
    }

    private bool MigrateLegacyHistory()
    {
        AiSavedChat<TMessage>[]? chats;
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > MaximumLegacyBytes) throw new InvalidDataException("Legacy chat history exceeds its size limit.");
            chats = JsonSerializer.Deserialize<AiSavedChat<TMessage>[]>(stream);
            if (chats is null || chats.Any(chat => !Valid(chat))) throw new JsonException();
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            return PreserveLegacy();
        }
        catch (Exception error) when (IsStorageError(error))
        {
            Trace.TraceWarning("Ask AI could not read legacy history: {0}", error.GetType().Name);
            return false;
        }
        try
        {
            foreach (var chat in chats.OrderByDescending(chat => chat.Updated).Take(maxSavedChats))
            {
                if (File.Exists(ChatPath(chat.Id))) continue;
                // Older builds also stamped the selected provider on replies assembled entirely on the PC.
                Write(chat.Messages[^1].Origin is null ? chat with { Provider = null } : chat);
            }
            DeleteIfPresent(path + ".tmp");
            File.Delete(path);
            return true;
        }
        catch (InvalidDataException) { return PreserveLegacy(); }
        catch (Exception error) when (IsStorageError(error))
        {
            Trace.TraceWarning("Ask AI could not migrate legacy history: {0}", error.GetType().Name);
            return false;
        }
    }

    private bool PreserveLegacy()
    {
        try
        {
            File.Move(path, path + ".invalid-" + Guid.NewGuid().ToString("N"));
            Trace.TraceWarning("Ask AI preserved unreadable legacy history separately.");
            return true;
        }
        catch (Exception error) when (IsStorageError(error))
        {
            Trace.TraceWarning("Ask AI could not move legacy history: {0}", error.GetType().Name);
            return false;
        }
    }

    private IEnumerable<FileInfo> PreservedLegacyFiles()
    {
        var folder = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (!folder.Exists) return [];
        var prefix = Path.GetFileName(path) + ".invalid-";
        return folder.EnumerateFiles(prefix + "*").Where(file =>
            file.Name.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(file.Name.AsSpan(prefix.Length), "N", out _));
    }

    private static bool Valid([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] AiSavedChat<TMessage>? chat) =>
        chat is { Id: var id, Messages.Length: >= 2 } && id != Guid.Empty &&
        (chat.Provider is null || Enum.IsDefined(chat.Provider.Value)) && chat.Messages.Length % 2 == 0 &&
        !chat.Messages.Where((message, index) => message is null || message.Content is null ||
            (index % 2 == 0 && message.HasReadings) ||
            message.Role != (index % 2 == 0 ? "user" : "assistant")).Any();

    public static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException;

    private static void DeleteIfPresent(string file)
    {
        try { File.Delete(file); }
        catch (DirectoryNotFoundException) { }
    }
}
