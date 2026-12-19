using System.IO;
using System.Text.Json;

namespace WinMon.Ai;

internal sealed record AiSavedMessage(string Role, string Content, string? WinMonData, AiReplyOrigin? Origin,
    AiProvider? SnapshotApproval = null, bool UsesWinMonContext = false,
    AiSnapshotLabel[]? SnapshotLabels = null, int[]? ReusedSnapshotIndices = null, AiPortOwnerReference? PortOwner = null,
    AiProvider? SnapshotAutoApproval = null)
{
    internal AiMessage Restore() => new(Role, Content)
    {
        WinMonData = WinMonData, Origin = Origin, SnapshotApproval = SnapshotApproval, UsesWinMonContext = UsesWinMonContext,
        SnapshotLabels = SnapshotLabels, ReusedSnapshotIndices = ReusedSnapshotIndices, PortOwner = PortOwner,
        SnapshotAutoApproval = SnapshotAutoApproval
    };
    internal static AiSavedMessage From(AiMessage message) =>
        new(message.Role, message.Content, message.WinMonData, message.Origin, message.SnapshotApproval,
            message.UsesWinMonContext, message.SnapshotLabels, message.ReusedSnapshotIndices, message.PortOwner,
            message.SnapshotAutoApproval);
}

internal sealed record AiSavedChat(Guid Id, DateTimeOffset Updated, AiProvider Provider, AiSavedMessage[] Messages);

internal sealed class AiChatHistory(string path)
{
    internal const int MaxSavedChats = 100;

    private readonly object _gate = new();
    private string TemporaryPath => path + ".tmp";

    internal Task<AiSavedChat[]> ReadAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            var chats = Read();
            var recent = KeepRecent(chats);
            if (recent.Length != chats.Length) Write(recent);
            return recent;
        }
    });

    internal Task SaveAsync(AiSavedChat chat) => Task.Run(() =>
    {
        lock (_gate)
        {
            var chats = Read().Where(saved => saved.Id != chat.Id).Prepend(chat);
            Write(KeepRecent(chats));
        }
    });

    internal Task<AiSavedChat[]> DeleteAsync(Guid chatId) => Task.Run(() =>
    {
        lock (_gate)
        {
            var chats = Read();
            var remaining = KeepRecent(chats.Where(chat => chat.Id != chatId));
            if (remaining.Length == chats.Length) return remaining;
            if (remaining.Length == 0) Clear();
            else Write(remaining);
            return remaining;
        }
    });

    internal Task ClearAsync() => Task.Run(() =>
    {
        lock (_gate) Clear();
    });

    private void Clear()
    {
        DeleteIfPresent(TemporaryPath);
        DeleteIfPresent(path);
    }

    private static AiSavedChat[] KeepRecent(IEnumerable<AiSavedChat> chats) =>
        chats.OrderByDescending(chat => chat.Updated).Take(MaxSavedChats).ToArray();

    private void Write(AiSavedChat[] chats)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            using (var stream = File.Create(TemporaryPath))
            {
                JsonSerializer.Serialize(stream, chats);
                stream.Flush(flushToDisk: true);
            }
            File.Move(TemporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(TemporaryPath);
        }
    }

    private AiSavedChat[] Read()
    {
        try
        {
            using var stream = File.OpenRead(path);
            var chats = JsonSerializer.Deserialize<AiSavedChat[]>(stream);
            if (chats is null || chats.Any(chat => chat is null || chat.Id == Guid.Empty ||
                    !Enum.IsDefined(chat.Provider) || chat.Messages is not { Length: >= 2 } ||
                    chat.Messages.Length % 2 != 0 ||
                    chat.Messages.Where((message, index) => message is null || message.Content is null ||
                        (index % 2 == 0 && message.WinMonData is not null) ||
                        message.Role != (index % 2 == 0 ? "user" : "assistant")).Any()))
                throw new JsonException();
            return chats;
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    internal static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException;

    private static void DeleteIfPresent(string file)
    {
        try { File.Delete(file); }
        catch (DirectoryNotFoundException) { }
    }
}
