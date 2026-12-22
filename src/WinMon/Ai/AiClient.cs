using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using MonCore.Monitoring;

namespace WinMon.Ai;

/// <summary>A message in WinMon's conversation, with what the panel and history keep alongside it. Only the role and content are sent.</summary>
internal sealed record AiMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content) : IAiContextMessage
{
    [JsonIgnore]
    internal string? WinMonData { get; init; }

    [JsonIgnore]
    internal AiReplyChart[]? Charts { get; init; }

    [JsonIgnore]
    internal AiPortOwnerReference? PortOwner { get; init; }

    [JsonIgnore]
    internal AiIncidentPair? IncidentMetricChoice { get; init; }

    [JsonIgnore]
    internal string? RecordedIncidentId { get; init; }

    [JsonIgnore]
    internal AiSnapshotLabel[]? SnapshotLabels { get; init; }

    [JsonIgnore]
    internal int[]? ReusedSnapshotIndices { get; init; }

    [JsonIgnore]
    internal AiProvider? SnapshotApproval { get; init; }

    [JsonIgnore]
    internal AiProvider? SnapshotAutoApproval { get; init; }

    [JsonIgnore]
    internal bool UsesWinMonContext { get; init; }

    /// <summary>The provider's answer was cut off or missing, so the question can be retried.</summary>
    [JsonIgnore]
    internal bool Incomplete { get; init; }

    /// <summary>When WinMon collected the readings for this reply, which is earlier than the reply after a retry.</summary>
    [JsonIgnore]
    internal DateTimeOffset? ReadingsAt { get; init; }

    /// <summary>What WinMon's own readings point to, for the buttons under the reply. It is never sent.</summary>
    [JsonIgnore]
    internal AiLead? Lead { get; init; }

    [JsonIgnore]
    internal AiReplyOrigin? Origin { get; init; }

    [JsonIgnore]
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

    internal async IAsyncEnumerable<AiChatUpdate> ChatAsync(AiPreferences preferences, string? key,
        IReadOnlyList<AiMessage> messages, AiDataSources available, IReadOnlyList<AiDataRound>? rounds,
        [EnumeratorCancellation] CancellationToken token, CaptureMetric? draftMetric = null, string? chartGuidance = null)
    {
        var tool = new AiDataTool(available, draftMetric);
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
