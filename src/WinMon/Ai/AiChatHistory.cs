using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using MonCore.Monitoring;

namespace WinMon.Ai;

internal sealed record AiSavedMessage(string Role, string Content, string? WinMonData, AiReplyOrigin? Origin,
    AiProvider? SnapshotApproval = null, bool UsesWinMonContext = false,
    AiSnapshotLabel[]? SnapshotLabels = null, int[]? ReusedSnapshotIndices = null, AiPortOwnerReference? PortOwner = null,
    AiProvider? SnapshotAutoApproval = null, AiTokenUsage? Usage = null, AiReplyChart[]? Charts = null,
    AiIncidentPair? IncidentMetricChoice = null, string? RecordedIncidentId = null,
    bool Incomplete = false, DateTimeOffset? ReadingsAt = null, AiLead? Lead = null)
{
    internal AiMessage Restore() => new(Role, Content)
    {
        WinMonData = WinMonData, Origin = Origin, SnapshotApproval = SnapshotApproval, UsesWinMonContext = UsesWinMonContext,
        SnapshotLabels = SnapshotLabels, ReusedSnapshotIndices = ReusedSnapshotIndices, PortOwner = PortOwner,
        SnapshotAutoApproval = SnapshotAutoApproval, Usage = Usage,
        Incomplete = Role == "assistant" && Incomplete, ReadingsAt = ReadingsAt,
        Lead = Role == "assistant" && Lead?.IsValid() == true ? Lead : null,
        IncidentMetricChoice = Role == "assistant" && IncidentMetricChoice is { IsValid: true } ? IncidentMetricChoice : null,
        RecordedIncidentId = Role == "assistant" && AiSavedIncidents.IsIncidentId(RecordedIncidentId) ? RecordedIncidentId : null,
        Charts = Role == "assistant" ? Charts?.Where(chart => chart is not null && chart.IsValid())
            .Take(AiReplyChart.MaxCharts).ToArray() : null
    };
    internal static AiSavedMessage From(AiMessage message) =>
        new(message.Role, message.Content, message.WinMonData, message.Origin, message.SnapshotApproval,
            message.UsesWinMonContext, message.SnapshotLabels, message.ReusedSnapshotIndices, message.PortOwner,
            message.SnapshotAutoApproval, message.Usage, message.Charts, message.IncidentMetricChoice, message.RecordedIncidentId,
            message.Incomplete, message.ReadingsAt, message.Lead);
}

internal sealed record AiSavedChat(Guid Id, DateTimeOffset Updated, AiProvider? Provider, AiSavedMessage[] Messages);

internal sealed record AiSavedChatSummary(Guid Id, DateTimeOffset Updated, AiProvider? Provider, string Question,
    string? OriginProvider)
{
    internal static AiSavedChatSummary From(AiSavedChat chat) => new(chat.Id, chat.Updated, chat.Provider,
        Limit(chat.Messages[0].Content, AiClient.PromptLimit),
        chat.Messages[^1].Origin?.Provider is { } provider ? Limit(provider, 256) : null);

    private static string Limit(string value, int length) => value.Length <= length ? value : value[..length];
}

internal sealed record AiChatListing(AiSavedChatSummary[] Chats, bool HasUnreadable, bool HasPreservedLegacy)
{
    internal bool CanClear => Chats.Length > 0 || HasUnreadable || HasPreservedLegacy;
}

internal sealed class AiChatHistory(string path, int maxSavedChats = AiChatHistory.MaxSavedChats)
{
    internal const int MaxSavedChats = 100;
    internal const long MaximumChatBytes = 8 * 1024 * 1024;
    private const long MaximumLegacyBytes = 64 * 1024 * 1024;
    private const int SummaryPrefixBytes = 32 * 1024;

    private readonly object _gate = new();
    private readonly string _folder = Path.ChangeExtension(path, null);

    internal Task<AiChatListing> ReadSummariesAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            var migrated = MigrateLegacyHistory();
            return ReadRecent(!migrated);
        }
    });

    internal Task<AiSavedChat?> ReadChatAsync(Guid id) => Task.Run(() =>
    {
        lock (_gate) return TryReadChat(new FileInfo(ChatPath(id)));
    });

    internal Task SaveAsync(AiSavedChat chat) => Task.Run(() =>
    {
        lock (_gate)
        {
            MigrateLegacyHistory();
            Write(chat);
            Prune();
        }
    });

    internal Task<AiChatListing> DeleteAsync(Guid chatId) => Task.Run(() =>
    {
        lock (_gate)
        {
            var migrated = MigrateLegacyHistory();
            DeleteIfPresent(ChatPath(chatId) + ".tmp");
            DeleteIfPresent(ChatPath(chatId));
            return ReadRecent(!migrated);
        }
    });

    internal Task ClearAsync() => Task.Run(() =>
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

    private void Write(AiSavedChat chat)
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
            AiSavedChat? previous;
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
                previous = JsonSerializer.Deserialize<AiSavedChat>(stream);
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
        summary is { Id: var id, Question.Length: <= AiClient.PromptLimit } && id != Guid.Empty &&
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
    private static AiSavedChat? TryReadChat(FileInfo file)
    {
        AiSavedChat? chat = null;
        try
        {
            using var stream = OpenBounded(file);
            chat = JsonSerializer.Deserialize<AiSavedChat>(stream);
        }
        catch (Exception error) when (IsStorageError(error)) { }
        if (Valid(chat) && file.Name == FileName(chat.Id)) return chat;
        Trace.TraceWarning("Ask AI skipped a damaged saved chat: {0}", file.Name);
        return null;
    }

    private bool MigrateLegacyHistory()
    {
        AiSavedChat[]? chats;
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > MaximumLegacyBytes) throw new InvalidDataException("Legacy chat history exceeds its size limit.");
            chats = JsonSerializer.Deserialize<AiSavedChat[]>(stream);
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

    private static bool Valid([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] AiSavedChat? chat) =>
        chat is { Id: var id, Messages.Length: >= 2 } && id != Guid.Empty &&
        (chat.Provider is null || Enum.IsDefined(chat.Provider.Value)) && chat.Messages.Length % 2 == 0 &&
        !chat.Messages.Where((message, index) => message is null || message.Content is null ||
            (index % 2 == 0 && message.WinMonData is not null) ||
            message.Role != (index % 2 == 0 ? "user" : "assistant")).Any();

    internal static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException;

    private static void DeleteIfPresent(string file)
    {
        try { File.Delete(file); }
        catch (DirectoryNotFoundException) { }
    }
}
