using System.Globalization;
using MonCore.Monitoring;

namespace WinMon.Ai;

/// <summary>What stood out in the readings behind a reply. WinMon records it from its own data, never from the model's text.</summary>
internal sealed record AiLead(DateTimeOffset? Time, CaptureMetric? Metric, string? Process)
{
    internal bool IsValid() => (Metric is not { } metric || Enum.IsDefined(metric)) &&
        (Process is not { } name || name.Length is > 0 and <= 260 && !name.Any(char.IsControl));

    /// <summary>A later read is usually the closer look, so it wins. A process keeps the metric it was ranked by.</summary>
    internal AiLead Over(AiLead? earlier) => earlier is null ? this :
        new(Time ?? earlier.Time, Process is null ? Metric ?? earlier.Metric : Metric, Process ?? earlier.Process);

    internal string TimeLabel(DateTime localNow) => Time is { } time
        ? time.LocalDateTime.ToString(time.LocalDateTime.Date == localNow.Date ? "t" : "g", CultureInfo.CurrentCulture) : "";
}

internal enum AiNextStepKind { History, Process, CaptureRule }

internal sealed record AiNextStep(AiNextStepKind Kind, string Label, AiLead Lead);
