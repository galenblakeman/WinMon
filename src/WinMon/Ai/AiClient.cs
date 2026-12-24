using System.Net.Http;
using System.Runtime.CompilerServices;
using MonCore.Monitoring;

namespace WinMon.Ai;

/// <summary>A message in WinMon's conversation, with what the panel and history keep alongside it. Only the role and content are sent.</summary>
internal sealed record AiMessage(string Role, string Content) : IAiContextMessage
{
    internal string? WinMonData { get; init; }

    internal AiReplyChart[]? Charts { get; init; }

    internal AiPortOwnerReference? PortOwner { get; init; }

    internal AiIncidentPair? IncidentMetricChoice { get; init; }

    internal string? RecordedIncidentId { get; init; }

    internal AiSnapshotLabel[]? SnapshotLabels { get; init; }

    internal int[]? ReusedSnapshotIndices { get; init; }

    internal AiProvider? SnapshotApproval { get; init; }

    internal AiProvider? SnapshotAutoApproval { get; init; }

    internal bool UsesWinMonContext { get; init; }

    /// <summary>The provider's answer was cut off or missing, so the question can be retried.</summary>
    internal bool Incomplete { get; init; }

    /// <summary>When WinMon collected the readings for this reply, which is earlier than the reply after a retry.</summary>
    internal DateTimeOffset? ReadingsAt { get; init; }

    /// <summary>What WinMon's own readings point to, for the buttons under the reply. It is never sent.</summary>
    internal AiLead? Lead { get; init; }

    internal AiReplyOrigin? Origin { get; init; }

    internal AiTokenUsage? Usage { get; init; }

    string? IAiContextMessage.Readings => WinMonData;
    bool IAiContextMessage.UsesReadings => UsesWinMonContext;
    AiProvider? IAiContextMessage.ReadingsApproval => SnapshotApproval;
}

/// <summary>Sends WinMon's conversation and read tool through the shared provider client.</summary>
internal sealed class AiClient(AiProviderClient provider)
{
    internal AiClient(HttpClient local, HttpClient cloud) : this(new AiProviderClient(local, cloud)) { }

    internal static AiClient Shared { get; } = new(AiProviderClient.Shared);

    internal Task<string[]> ListModelsAsync(AiPreferences preferences, string? key, CancellationToken token) =>
        provider.ListModelsAsync(preferences, key, token);

    /// <param name="question">The question alone, when the last message also carries earlier readings.</param>
    internal async IAsyncEnumerable<AiChatUpdate> ChatAsync(AiPreferences preferences, string? key,
        IReadOnlyList<AiMessage> messages, AiDataSources available, IReadOnlyList<AiDataRound>? rounds,
        [EnumeratorCancellation] CancellationToken token, CaptureMetric? draftMetric = null, string? chartGuidance = null,
        string? question = null)
    {
        var tool = new AiDataTool(available, draftMetric,
            preferences.IsCloud || rounds is { Count: > 0 } ? null : question ?? messages[^1].Content, explicitRanges: preferences.IsCloud);
        var request = AiDataTool.Request(preferences, messages, available, rounds, draftMetric, chartGuidance);
        await foreach (var update in provider.ChatAsync(preferences, key, request, token).ConfigureAwait(false))
        {
            if (update.ToolCalls is { } calls)
            {
                foreach (var call in tool.Read(calls)) yield return new AiChatUpdate(DataCall: call);
                continue;
            }
            yield return new AiChatUpdate(update.Text, Model: update.Model, Usage: update.Usage, CutOff: update.CutOff);
        }
    }
}
