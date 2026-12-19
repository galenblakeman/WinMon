namespace WinMon.Ai;

internal static class AiConversationContext
{
    private const int MessageLimit = 12;

    internal static AiMessage[] Select(AiMessage[] conversation, bool allowData)
    {
        var start = Math.Max(0, conversation.Length - MessageLimit);
        if (!allowData)
        {
            // Follow-up answers can repeat data even when WinMon did not collect a fresh snapshot.
            var lastDataReply = Array.FindLastIndex(conversation, message =>
                message.WinMonData is not null || message.UsesWinMonContext);
            return conversation[Math.Max(start, lastDataReply + 1)..];
        }

        var lastSnapshot = Array.FindLastIndex(conversation, message => message.WinMonData is not null);
        if (lastSnapshot < 0 || lastSnapshot >= start) return conversation[start..];

        // Keep the last evidence-bearing question and answer when it falls outside the rolling window.
        return [conversation[lastSnapshot - 1], conversation[lastSnapshot], .. conversation[(start + 2)..]];
    }

    internal static string SnapshotText(AiMessage[] prior) =>
        string.Join("\n\n", prior.Select(message => message.WinMonData).OfType<string>());

    internal static int[] SnapshotIndices(AiMessage[] conversation, AiMessage[] prior) =>
        prior.Where(message => message.WinMonData is not null)
            .Select(message => Array.FindLastIndex(conversation, candidate => ReferenceEquals(candidate, message)))
            .Where(index => index >= 0).ToArray();

    internal static AiSnapshotLink[] SnapshotLinks(IReadOnlyList<AiMessage> conversation, int replyIndex)
    {
        if (conversation[replyIndex].ReusedSnapshotIndices is not { Length: > 0 } indices) return [];

        var links = new List<AiSnapshotLink>();
        foreach (var index in indices.Distinct())
        {
            if (index < 0 || index >= replyIndex || conversation[index] is not { Role: "assistant", WinMonData: { } context } source)
                continue;
            var labels = source.SnapshotLabels is { Length: > 0 } recorded
                ? recorded
                : context.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(part => part.Contains('\n') || part.Length == context.Length)
                    .Select(part => AiSnapshotLabel.FromContext(part)).ToArray();
            foreach (var label in labels)
                if (label is not null && !string.IsNullOrWhiteSpace(label.Source))
                    links.Add(AiSnapshotLink.Create(index, label));
        }
        return links.ToArray();
    }

    internal static bool NeedsApproval(AiMessage[] prior, AiProvider? lastProvider, AiProvider provider) =>
        prior.Length > 0 && (lastProvider != provider ||
                             prior.Any(message => message.WinMonData is not null && message.SnapshotApproval != provider));
}
