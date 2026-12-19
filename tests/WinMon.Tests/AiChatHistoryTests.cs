using System.IO;
using System.Text.Json;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiChatHistoryTests
{
    [Test]
    public async Task ReopensWholeChatsWithSnapshotsAndClearsTheirFiles()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            var history = new AiChatHistory(path);
            var first = Chat(AiProvider.Ollama, "Hardware question", "WinMon hardware snapshot");
            var second = Chat(AiProvider.OpenAi, "General question") with { Updated = first.Updated.AddMinutes(1) };
            await history.SaveAsync(first);
            await history.SaveAsync(second);
            var reopened = new AiChatHistory(path);
            var chats = await reopened.ReadAsync();
            Assert.That(chats.Select(chat => chat.Id), Is.EqualTo(new[] { second.Id, first.Id }));
            var reply = chats[1].Messages[1].Restore();
            Assert.That(reply.WinMonData, Is.EqualTo("WinMon hardware snapshot"));
            Assert.That(reply.Origin, Is.EqualTo(new AiReplyOrigin("fixture-model", "Ollama")));

            var label = new AiSnapshotLabel("Hardware Info", "Inventory collected · 2026-12-19 09:15:00 +00:00");
            var approved = first.Messages[1] with { SnapshotApproval = AiProvider.Claude, SnapshotLabels = [label] };
            var dependent = second.Messages[1] with { UsesWinMonContext = true, ReusedSnapshotIndices = [1] };
            await reopened.SaveAsync(first with
            {
                Provider = AiProvider.Claude,
                Updated = second.Updated.AddMinutes(1),
                Messages = [first.Messages[0], approved, second.Messages[0], dependent]
            });
            var continued = await history.ReadAsync();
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

            await File.WriteAllTextAsync(path + ".tmp", "interrupted chat write");
            await reopened.ClearAsync();
            Assert.That(await history.ReadAsync(), Is.Empty);
            Assert.That(directory.GetFiles(), Is.Empty);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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
    public void AReadFailureDoesNotReplaceSavedHistory()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "ask-ai-history.json");
        try
        {
            const string invalid = "[\"damaged chat history\"";
            File.WriteAllText(path, invalid);
            var history = new AiChatHistory(path);
            Assert.ThrowsAsync<JsonException>(() => history.SaveAsync(Chat(AiProvider.Ollama, "New question")));
            Assert.That(File.ReadAllText(path), Is.EqualTo(invalid));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static AiSavedChat Chat(AiProvider provider, string question, string? snapshot = null) =>
        new(Guid.NewGuid(), DateTimeOffset.UtcNow, provider,
            [new("user", question, null, null), new("assistant", "Answer", snapshot, new("fixture-model", provider.ToString()))]);
}
