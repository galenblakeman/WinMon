using System.Globalization;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Resources;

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

/// <summary>A question that asks WinMon to show something in Processes or History, such as "Take me to the spike in History".</summary>
internal static partial class AiNavigationRequest
{
    internal static AiNextStepKind? Destination(string question) => Request().Match(question) is { Success: true } match
        ? match.Groups["tab"].Value.Equals("history", StringComparison.OrdinalIgnoreCase)
            ? AiNextStepKind.History : AiNextStepKind.Process
        : Phrased(question, Strings.AiNextStepProcess) ? AiNextStepKind.Process
        : Phrased(question, Strings.AiNextStepHistory) ? AiNextStepKind.History
        : null;

    /// <summary>Other languages match the wording of the button itself, such as "vmmem in Prozessen anzeigen".</summary>
    private static bool Phrased(string question, string label) => label.Split("{0}") is [var before, var after] &&
        Regex.IsMatch(question.Trim().TrimEnd('?', '.', '!', '？', '。', '！'),
            "^" + Flexible(before) + @"\S.*?" + Flexible(after) + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // Spaces around the app name are optional, as in Japanese or Chinese questions typed without them.
    private static string Flexible(string text) => string.Join(@"\s*", text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(Regex.Escape)) is { Length: > 0 } words ? @"\s*" + words + @"\s*" : "";

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:can|could|would)\s+you\s+)?(?:please\s+)?" +
        @"(?:show(?:\s+me)?|take\s+me\s+to|go\s+to|open|jump\s+to|navigate\s+to|bring\s+up|find)\b[^?\r\n]*?" +
        @"\b(?:in|on)\s+(?:the\s+)?(?<tab>processes|history)(?:\s+(?:tab|view|window|list))?\s*(?:please\s*)?[?.!]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Request();
}
