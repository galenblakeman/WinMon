using System.Diagnostics;
using System.IO;
using System.Text.Json;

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

internal sealed class AiChatHistory(string path)
{
    internal const int MaxSavedChats = 100;

    private readonly object _gate = new();
    private readonly string _folder = Path.ChangeExtension(path, null);

    internal Task<AiSavedChat[]> ReadAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            MigrateLegacyHistory();
            return ReadRecent();
        }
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

    internal Task<AiSavedChat[]> DeleteAsync(Guid chatId) => Task.Run(() =>
    {
        lock (_gate)
        {
            MigrateLegacyHistory();
            var remaining = Prune().Where(file => file.Name != FileName(chatId)).Select(TryReadChat).OfType<AiSavedChat>().ToArray();
            DeleteIfPresent(ChatPath(chatId) + ".tmp");
            DeleteIfPresent(ChatPath(chatId));
            return remaining;
        }
    });

    internal Task ClearAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            DeleteIfPresent(path);
            DeleteIfPresent(path + ".tmp");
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
        foreach (var file in files.Skip(MaxSavedChats)) file.Delete();
        return files.Take(MaxSavedChats).ToArray();
    }

    private AiSavedChat[] ReadRecent() => Prune().Select(TryReadChat).OfType<AiSavedChat>().ToArray();

    private void Write(AiSavedChat chat)
    {
        var destination = ChatPath(chat.Id);
        var temporary = destination + ".tmp";
        Directory.CreateDirectory(_folder);
        try
        {
            using (var stream = File.Create(temporary))
            {
                JsonSerializer.Serialize(stream, chat);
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

    // Leave a damaged chat on disk and keep the others available.
    private static AiSavedChat? TryReadChat(FileInfo file)
    {
        AiSavedChat? chat = null;
        try
        {
            using var stream = file.OpenRead();
            chat = JsonSerializer.Deserialize<AiSavedChat>(stream);
        }
        catch (JsonException) { }
        if (Valid(chat) && file.Name == FileName(chat.Id)) return chat;
        Trace.TraceWarning("Ask AI skipped a damaged saved chat: {0}", file.Name);
        return null;
    }

    private void MigrateLegacyHistory()
    {
        AiSavedChat[]? chats;
        try
        {
            using var stream = File.OpenRead(path);
            chats = JsonSerializer.Deserialize<AiSavedChat[]>(stream);
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }
        if (chats is null || chats.Any(chat => !Valid(chat))) throw new JsonException();
        foreach (var chat in chats.OrderByDescending(chat => chat.Updated).Take(MaxSavedChats))
        {
            if (File.Exists(ChatPath(chat.Id))) continue;
            // Older builds also stamped the selected provider on replies assembled entirely on the PC.
            Write(chat.Messages[^1].Origin is null ? chat with { Provider = null } : chat);
        }
        DeleteIfPresent(path + ".tmp");
        File.Delete(path);
    }

    private static bool Valid([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] AiSavedChat? chat) =>
        chat is { Id: var id, Messages.Length: >= 2 } && id != Guid.Empty &&
        (chat.Provider is null || Enum.IsDefined(chat.Provider.Value)) && chat.Messages.Length % 2 == 0 &&
        !chat.Messages.Where((message, index) => message is null || message.Content is null ||
            (index % 2 == 0 && message.WinMonData is not null) ||
            message.Role != (index % 2 == 0 ? "user" : "assistant")).Any();

    internal static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException;

    private static void DeleteIfPresent(string file)
    {
        try { File.Delete(file); }
        catch (DirectoryNotFoundException) { }
    }
}
