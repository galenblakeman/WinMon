using System.IO;
using System.Text.Json;
using NUnit.Framework;
using WinMon.Ai;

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

            var approved = first.Messages[1] with { SnapshotApproval = AiProvider.Claude };
            var dependent = second.Messages[1] with { UsesWinMonContext = true };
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
        Assert.That(AiConversationContext.Select(chat, allowData: false), Is.Empty);
        Assert.That(AiConversationContext.NeedsApproval(prior, AiProvider.OpenAi, AiProvider.OpenAi), Is.True);

        prior[1] = original with { SnapshotApproval = AiProvider.OpenAi };
        Assert.That(AiConversationContext.NeedsApproval(prior, AiProvider.OpenAi, AiProvider.OpenAi), Is.False);
        Assert.That(AiConversationContext.NeedsApproval(prior, AiProvider.OpenAi, AiProvider.Claude), Is.True);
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
