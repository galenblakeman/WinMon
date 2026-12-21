using System.IO;
using System.Text.Json;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiChatHistoryTests
{
    [Test]
    public async Task ReadRejectsSnapshotMetadataOnAUserMessage()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var chat = Chat(AiProvider.Ollama, "First question");
            var remaining = Enumerable.Range(1, 6).SelectMany(index => Chat(AiProvider.Ollama, $"Question {index}").Messages);
            chat = chat with { Messages = [chat.Messages[0] with { WinMonData = "Invalid snapshot" }, chat.Messages[1], .. remaining] };
            var content = JsonSerializer.Serialize(new[] { chat });
            await File.WriteAllTextAsync(path, content);

            var history = new AiChatHistory(path);
            Assert.That((await history.ReadSummariesAsync()).Chats, Is.Empty);
            Assert.That(await File.ReadAllTextAsync(directory.GetFiles("*.invalid-*").Single().FullName), Is.EqualTo(content));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task ReopensWholeChatsWithSnapshotsAndClearsTheirFiles()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var history = new AiChatHistory(path);
            var first = Chat(AiProvider.Ollama, "Hardware question", "WinMon hardware snapshot");
            var usage = new AiTokenUsage(1940, 378, 2, 1);
            first.Messages[1] = AiSavedMessage.From(first.Messages[1].Restore() with { Usage = usage });
            var second = Chat(AiProvider.OpenAi, "General question") with { Updated = first.Updated.AddMinutes(1) };
            await history.SaveAsync(first);
            await history.SaveAsync(second);
            var reopened = new AiChatHistory(path);
            var chats = await ReadAllAsync(reopened);
            Assert.That(chats.Select(chat => chat.Id), Is.EqualTo(new[] { second.Id, first.Id }));
            var reply = chats[1].Messages[1].Restore();
            Assert.That(reply.WinMonData, Is.EqualTo("WinMon hardware snapshot"));
            Assert.That(reply.Origin, Is.EqualTo(new AiReplyOrigin("fixture-model", "Ollama")));
            Assert.That(reply.Usage, Is.EqualTo(usage));
            Assert.That(chats[0].Messages[1].Restore().Usage, Is.Null);

            var label = new AiSnapshotLabel("Hardware Info", "Inventory collected · 2026-12-19 09:15:00 +00:00");
            var approved = first.Messages[1] with { SnapshotApproval = AiProvider.Claude, SnapshotLabels = [label] };
            var dependent = second.Messages[1] with { UsesWinMonContext = true, ReusedSnapshotIndices = [1] };
            await reopened.SaveAsync(first with
            {
                Provider = AiProvider.Claude,
                Updated = second.Updated.AddMinutes(1),
                Messages = [first.Messages[0], approved, second.Messages[0], dependent]
            });
            var continued = await ReadAllAsync(history);
            Assert.That(continued.Select(chat => chat.Id), Is.EqualTo(new[] { first.Id, second.Id }));
            Assert.That(continued[0].Messages, Has.Length.EqualTo(4));
            Assert.That(continued[0].Provider, Is.EqualTo(AiProvider.Claude));
            Assert.That(continued[0].Messages[1].Restore().SnapshotApproval, Is.EqualTo(AiProvider.Claude));
            Assert.That(continued[0].Messages[3].Restore().UsesWinMonContext, Is.True);
            var restored = continued[0].Messages.Select(message => message.Restore()).ToArray();
            Assert.That(AiConversationContext.SnapshotLinks(restored, 3), Is.EqualTo(new[]
            {
                new AiSnapshotLink(1, Strings.Format(Strings.AiEarlierSnapshot, label.Source), label.Observation)
            }));

            await File.WriteAllTextAsync(ChatPath(path, first.Id) + ".tmp", "interrupted chat write");
            await File.WriteAllTextAsync(path + ".tmp", "interrupted legacy write");
            await reopened.ClearAsync();
            Assert.That(await ReadAllAsync(history), Is.Empty);
            Assert.That(directory.GetFiles("*", SearchOption.AllDirectories), Is.Empty);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task DeleteRemovesOnlyTheSelectedChatAndItsSnapshot()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var history = new AiChatHistory(path);
            var deleted = Chat(AiProvider.OpenAi, "Deleted question", "Deleted snapshot");
            var kept = Chat(AiProvider.Ollama, "Kept question", "Kept snapshot");
            await history.SaveAsync(deleted);
            await history.SaveAsync(kept);

            Assert.That((await history.DeleteAsync(deleted.Id)).Chats.Select(chat => chat.Id), Is.EqualTo(new[] { kept.Id }));
            var reloaded = await ReadAllAsync(new AiChatHistory(path));
            Assert.That(reloaded.Single().Messages[1].WinMonData, Is.EqualTo("Kept snapshot"));
            Assert.That(File.Exists(ChatPath(path, deleted.Id)), Is.False);

            await history.DeleteAsync(kept.Id);
            Assert.That(directory.GetFiles("*", SearchOption.AllDirectories), Is.Empty);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task SaveRetainsTheMostRecentlyUpdatedChats()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var starting = ChatsByAge(SmallLimit);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(starting.Reverse()));
            var history = new AiChatHistory(path, SmallLimit);
            var now = starting[^1].Updated.AddMinutes(1);
            var continued = starting[0] with { Updated = now };
            var added = Chat(AiProvider.Ollama, "New question") with { Updated = now.AddMinutes(1) };
            await history.SaveAsync(continued);
            await history.SaveAsync(added);

            var saved = await ReadAllAsync(history);
            Assert.That(saved.Select(chat => chat.Id), Is.EqualTo(
                new[] { added.Id, continued.Id }.Concat(starting.Skip(2).Reverse().Select(chat => chat.Id))));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task ReadPrunesAnOversizedHistoryFromAnEarlierVersion()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var starting = ChatsByAge(SmallLimit + 1);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(starting));
            var retained = (await ReadAllAsync(new AiChatHistory(path, SmallLimit))).Select(chat => chat.Id);
            Assert.That(retained, Is.EqualTo(starting.Skip(1).Reverse().Select(chat => chat.Id)));
            Assert.That(File.Exists(path), Is.False);
            Assert.That(File.Exists(ChatPath(path, starting[0].Id)), Is.False);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task SavingOneChatDoesNotReadOrRewriteAnotherChat()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var history = new AiChatHistory(path);
            var first = Chat(AiProvider.OpenAi, "First");
            var second = Chat(AiProvider.Claude, "Second") with { Updated = first.Updated.AddMinutes(1) };
            await history.SaveAsync(first);
            await history.SaveAsync(second);

            var untouched = ChatPath(path, first.Id);
            var before = File.GetLastWriteTimeUtc(untouched);
            using (File.Open(untouched, FileMode.Open, FileAccess.Read, FileShare.None))
                await history.SaveAsync(second with { Updated = second.Updated.AddMinutes(1) });

            Assert.That(File.GetLastWriteTimeUtc(untouched), Is.EqualTo(before));
            Assert.That((await ReadAllAsync(history))[0].Updated, Is.EqualTo(second.Updated.AddMinutes(1)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task LegacyLocalReplyDoesNotVouchForAProvider()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var chat = Chat(AiProvider.Claude, "Show disk capacity", "Free space");
            chat.Messages[1] = chat.Messages[1] with { Origin = null };
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new[] { chat }));
            var history = new AiChatHistory(path);

            Assert.That((await ReadAllAsync(history)).Single().Provider, Is.Null);
            Assert.That(File.Exists(path), Is.False);
            Assert.That((await ReadAllAsync(new AiChatHistory(path))).Single().Messages[1].WinMonData,
                Is.EqualTo("Free space"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task ADamagedChatLeavesTheOthersAvailable()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var history = new AiChatHistory(path);
            var kept = Chat(AiProvider.Ollama, "Kept");
            var removed = Chat(AiProvider.Ollama, "Removed");
            var damaged = Chat(AiProvider.Ollama, "Damaged");
            foreach (var chat in new[] { kept, removed, damaged }) await history.SaveAsync(chat);
            await File.WriteAllTextAsync(ChatPath(path, damaged.Id), "{");

            Assert.That((await ReadAllAsync(history)).Select(chat => chat.Id), Is.EquivalentTo(new[] { kept.Id, removed.Id }));
            Assert.That((await history.DeleteAsync(removed.Id)).Chats.Select(chat => chat.Id), Is.EqualTo(new[] { kept.Id }));
            Assert.That(File.Exists(ChatPath(path, damaged.Id)), Is.True);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string ChatPath(string legacyPath, Guid id) =>
        Path.Combine(Path.ChangeExtension(legacyPath, null), id.ToString("N") + ".json");

    [Test]
    public void OlderSnapshotStaysAvailableButNeedsApprovalFromEachNewDestination()
    {
        var original = new AiMessage("assistant", "Hardware reply") { WinMonData = "Example hardware" };
        var followUps = Enumerable.Range(1, 8).SelectMany(index =>
            new AiMessage[] { new("user", $"Question {index}"), new("assistant", $"Reply {index}") { UsesWinMonContext = true } });
        AiMessage[] chat = [new("user", "My hardware"), original, .. followUps];
        var prior = AiConversationContext.Select(chat, allowData: true);
        Assert.That(prior, Has.Length.EqualTo(12));
        Assert.That(prior[1], Is.SameAs(original));
        Assert.That(AiConversationContext.SnapshotText(prior), Is.EqualTo("Example hardware"));
        Assert.That(AiConversationContext.SnapshotIndices(chat, prior), Is.EqualTo(new[] { 1 }));
        var disabled = AiConversationContext.Select(chat, allowData: false);
        Assert.That(disabled, Is.Empty);
        Assert.That(AiConversationContext.SnapshotIndices(chat, disabled), Is.Empty);
        Assert.That(AiConversationContext.NeedsApproval(prior, AiProvider.OpenAi, AiProvider.OpenAi), Is.True);

        prior[1] = original with { SnapshotApproval = AiProvider.OpenAi };
        Assert.That(AiConversationContext.NeedsApproval(prior, AiProvider.OpenAi, AiProvider.OpenAi), Is.False);
        Assert.That(AiConversationContext.NeedsApproval(prior, AiProvider.OpenAi, AiProvider.Claude), Is.True);
    }

    [Test]
    public void EvidenceLinksUseRecordedCoverageAndResolveLegacySnapshots()
    {
        const string source = "History · Background collection";
        const string window = "Requested window · 14:13 – 14:17";
        const string observed = "Recorded samples · 14:14 – 14:16";
        var history = $"{source}\n{window}\n{observed}\nCPU · 42%";
        var earlier = new AiMessage("assistant", "Old answer") { WinMonData = "Hardware Info\nCollected at 09:15\nGPU" };
        var latest = new AiMessage("assistant", "History answer")
        {
            WinMonData = history,
            SnapshotLabels = [AiSnapshotLabel.FromContext(history, history: true)]
        };
        var reply = new AiMessage("assistant", "Follow-up") { ReusedSnapshotIndices = [1, 3, 1, 5, 99] };
        AiMessage[] conversation = [new("user", "Hardware?"), earlier, new("user", "History?"), latest, new("user", "More?"), reply];
        Assert.That(AiConversationContext.SnapshotLinks(conversation, 5), Is.EqualTo(new[]
        {
            new AiSnapshotLink(1, Strings.Format(Strings.AiEarlierSnapshot, "Hardware Info"), "Collected at 09:15"),
            new AiSnapshotLink(3, Strings.Format(Strings.AiEarlierSnapshot, source), observed)
        }));
    }

    [Test]
    public async Task DamagedLegacyHistoryIsPreservedWithoutBlockingNewChats()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            const string invalid = "[\"damaged chat history\"";
            File.WriteAllText(path, invalid);
            var history = new AiChatHistory(path);
            var chat = Chat(AiProvider.Ollama, "New question");
            await history.SaveAsync(chat);
            var listing = await history.ReadSummariesAsync();
            Assert.That(listing.Chats.Select(row => row.Id), Is.EqualTo(new[] { chat.Id }));
            Assert.That(listing.HasPreservedLegacy, Is.True);
            Assert.That(await File.ReadAllTextAsync(directory.GetFiles("*.invalid-*").Single().FullName), Is.EqualTo(invalid));
            Assert.That(File.Exists(path), Is.False);
            await history.ClearAsync();
            Assert.That(directory.GetFiles("*", SearchOption.AllDirectories), Is.Empty);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public async Task LockedChatDoesNotBlockListingOrDeletingOtherChats()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var history = new AiChatHistory(path);
            var locked = Chat(AiProvider.Ollama, "Locked");
            var kept = Chat(AiProvider.Ollama, "Kept");
            var deleted = Chat(AiProvider.Ollama, "Deleted");
            foreach (var chat in new[] { locked, kept, deleted }) await history.SaveAsync(chat);
            using (File.Open(ChatPath(path, locked.Id), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var listing = await history.ReadSummariesAsync();
                Assert.That(listing.HasUnreadable, Is.True);
                Assert.That(listing.Chats.Select(chat => chat.Id), Is.EquivalentTo(new[] { kept.Id, deleted.Id }));
                Assert.That((await history.DeleteAsync(deleted.Id)).Chats.Select(chat => chat.Id), Is.EqualTo(new[] { kept.Id }));
                Assert.That(await history.ReadChatAsync(locked.Id), Is.Null);
            }
            Assert.That((await history.ReadSummariesAsync()).Chats.Select(chat => chat.Id),
                Is.EquivalentTo(new[] { kept.Id, locked.Id }));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public async Task ListingDoesNotReadTranscriptAndOversizedSavePreservesPreviousChat()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var history = new AiChatHistory(path);
            var chat = Chat(AiProvider.Ollama, "First", new string('x', 100_000));
            await history.SaveAsync(chat);
            var file = ChatPath(path, chat.Id);
            var small = await File.ReadAllTextAsync(file);
            var large = chat with { Messages = [chat.Messages[0], chat.Messages[1] with
                { WinMonData = new string('x', (int)AiChatHistory.MaximumChatBytes) }] };
            Assert.ThrowsAsync<InvalidDataException>(() => history.SaveAsync(large));
            Assert.That(await File.ReadAllTextAsync(file), Is.EqualTo(small));

            // The valid summary precedes the transcript, so a broken transcript is discovered only on selection.
            await File.WriteAllTextAsync(file, small[..small.IndexOf("\"Messages\"", StringComparison.Ordinal)] + "\"Messages\":}");
            var listing = await history.ReadSummariesAsync();
            Assert.That(listing.Chats.Single().Question, Is.EqualTo("First"));
            Assert.That(await history.ReadChatAsync(chat.Id), Is.Null);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public async Task OldIndividualChatIsUpgradedOnFirstListing()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var chat = Chat(AiProvider.Ollama, "Old question", "Evidence");
            var file = ChatPath(path, chat.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(chat));
            var history = new AiChatHistory(path);
            Assert.That((await history.ReadSummariesAsync()).Chats.Single().Question, Is.EqualTo("Old question"));
            Assert.That(await File.ReadAllTextAsync(file), Does.StartWith("{\"Summary\":"));
            Assert.That((await history.ReadChatAsync(chat.Id))!.Messages[^1].WinMonData, Is.EqualTo("Evidence"));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task<AiSavedChat[]> ReadAllAsync(AiChatHistory history)
    {
        var listing = await history.ReadSummariesAsync();
        return (await Task.WhenAll(listing.Chats.Select(chat => history.ReadChatAsync(chat.Id)))).OfType<AiSavedChat>().ToArray();
    }

    // Each chat is flushed to disk, so the limit tests use a small one rather than writing a hundred files.
    private const int SmallLimit = 3;

    private static AiSavedChat[] ChatsByAge(int count) =>
        Enumerable.Range(0, count).Select(index => Chat(AiProvider.Ollama, $"Question {index}") with
        {
            Updated = DateTimeOffset.UnixEpoch.AddMinutes(index)
        }).ToArray();

    private static AiSavedChat Chat(AiProvider provider, string question, string? snapshot = null) =>
        new(Guid.NewGuid(), DateTimeOffset.UtcNow, provider,
            [new("user", question, null, null), new("assistant", "Answer", snapshot, new("fixture-model", provider.ToString()))]);
}
