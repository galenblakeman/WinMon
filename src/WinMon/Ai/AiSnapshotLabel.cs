using WinMon.Resources;

namespace WinMon.Ai;

/// <summary>Identifies the source and observation shown in a WinMon snapshot.</summary>
internal sealed record AiSnapshotLabel(string Source, string? Observation)
{
    internal static AiSnapshotLabel FromContext(string context, bool history = false)
    {
        // The WinMon formatters put the source and observation before the readings.
        // History puts the requested window first, then its actual recorded coverage.
        var lines = context.Split('\n', 4, StringSplitOptions.TrimEntries);
        var observationIndex = history ? 2 : 1;
        return new(lines[0], lines.Length > observationIndex ? lines[observationIndex] : null);
    }
}

internal sealed record AiSnapshotLink(int MessageIndex, string Text, string? Observation)
{
    internal static AiSnapshotLink Create(int messageIndex, AiSnapshotLabel label) =>
        new(messageIndex, Strings.Format(Strings.AiEarlierSnapshot, label.Source), label.Observation);

    /// <summary>Links to the earlier snapshots a reply reused.</summary>
    internal static AiSnapshotLink[] ForReply(IReadOnlyList<AiMessage> conversation, int replyIndex)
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
                    links.Add(Create(index, label));
        }
        return links.ToArray();
    }
}
