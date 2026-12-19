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

    internal static bool NeedsApproval(AiMessage[] prior, AiProvider? lastProvider, AiProvider provider) =>
        prior.Length > 0 && (lastProvider != provider ||
                             prior.Any(message => message.WinMonData is not null && message.SnapshotApproval != provider));
}
