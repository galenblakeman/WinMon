namespace MonCore.Ai;

/// <summary>A conversation message as context selection needs to see it.</summary>
public interface IAiContextMessage
{
    /// <summary>Readings the host attached to a reply.</summary>
    string? Readings { get; }
    /// <summary>Whether the reply drew on earlier readings without attaching new ones.</summary>
    bool UsesReadings { get; }
    /// <summary>The provider the user approved this reply's readings for.</summary>
    AiProvider? ReadingsApproval { get; }
}

public static class AiConversationContext
{
    private const int MessageLimit = 12;

    public static T[] Select<T>(T[] conversation, bool allowData) where T : class, IAiContextMessage
    {
        var start = Math.Max(0, conversation.Length - MessageLimit);
        if (!allowData)
        {
            // Follow-up answers can repeat data even when the host did not collect a fresh snapshot.
            var lastDataReply = Array.FindLastIndex(conversation, message =>
                message.Readings is not null || message.UsesReadings);
            return conversation[Math.Max(start, lastDataReply + 1)..];
        }

        var lastSnapshot = Array.FindLastIndex(conversation, message => message.Readings is not null);
        if (lastSnapshot < 0 || lastSnapshot >= start) return conversation[start..];

        // Keep the last evidence-bearing question and answer when it falls outside the rolling window.
        return [conversation[lastSnapshot - 1], conversation[lastSnapshot], .. conversation[(start + 2)..]];
    }

    public static string SnapshotText<T>(T[] prior) where T : IAiContextMessage =>
        string.Join("\n\n", prior.Select(message => message.Readings).OfType<string>());

    public static int[] SnapshotIndices<T>(T[] conversation, T[] prior) where T : class, IAiContextMessage =>
        prior.Where(message => message.Readings is not null)
            .Select(message => Array.FindLastIndex(conversation, candidate => ReferenceEquals(candidate, message)))
            .Where(index => index >= 0).ToArray();

    public static bool NeedsApproval<T>(T[] prior, AiProvider? lastProvider, AiProvider provider) where T : IAiContextMessage =>
        prior.Length > 0 && (lastProvider != provider ||
                             prior.Any(message => message.Readings is not null && message.ReadingsApproval != provider));
}
