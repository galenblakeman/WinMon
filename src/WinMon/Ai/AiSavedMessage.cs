namespace WinMon.Ai;

internal sealed record AiSavedMessage(string Role, string Content, string? WinMonData, AiReplyOrigin? Origin,
    AiProvider? SnapshotApproval = null, bool UsesWinMonContext = false,
    AiSnapshotLabel[]? SnapshotLabels = null, int[]? ReusedSnapshotIndices = null, AiPortOwnerReference? PortOwner = null,
    AiProvider? SnapshotAutoApproval = null, AiTokenUsage? Usage = null, AiReplyChart[]? Charts = null,
    AiIncidentPair? IncidentMetricChoice = null, string? RecordedIncidentId = null,
    bool Incomplete = false, DateTimeOffset? ReadingsAt = null, AiLead? Lead = null) : IAiSavedMessage
{
    bool IAiSavedMessage.HasReadings => WinMonData is not null;

    internal AiMessage Restore() => new(Role, Content)
    {
        WinMonData = WinMonData, Origin = Origin, SnapshotApproval = SnapshotApproval, UsesWinMonContext = UsesWinMonContext,
        SnapshotLabels = SnapshotLabels, ReusedSnapshotIndices = ReusedSnapshotIndices, PortOwner = PortOwner,
        SnapshotAutoApproval = SnapshotAutoApproval, Usage = Usage,
        Incomplete = Role == "assistant" && Incomplete, ReadingsAt = ReadingsAt,
        Lead = Role == "assistant" && Lead?.IsValid() == true ? Lead : null,
        IncidentMetricChoice = Role == "assistant" && IncidentMetricChoice is { IsValid: true } ? IncidentMetricChoice : null,
        RecordedIncidentId = Role == "assistant" && AiSavedIncidents.IsIncidentId(RecordedIncidentId) ? RecordedIncidentId : null,
        Charts = Role == "assistant" ? Charts?.Where(chart => chart is not null && chart.IsValid())
            .Take(AiReplyChart.MaxCharts).ToArray() : null
    };
    internal static AiSavedMessage From(AiMessage message) =>
        new(message.Role, message.Content, message.WinMonData, message.Origin, message.SnapshotApproval,
            message.UsesWinMonContext, message.SnapshotLabels, message.ReusedSnapshotIndices, message.PortOwner,
            message.SnapshotAutoApproval, message.Usage, message.Charts, message.IncidentMetricChoice, message.RecordedIncidentId,
            message.Incomplete, message.ReadingsAt, message.Lead);
}
