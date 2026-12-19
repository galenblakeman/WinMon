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
}
