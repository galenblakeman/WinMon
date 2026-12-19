using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Preferences;

namespace WinMon.Ai;

internal sealed partial record AiCaptureDraft(double Threshold, int Seconds)
{
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    internal bool IsValid => double.IsFinite(Threshold) && Threshold >= 1 &&
                             Threshold <= CaptureRuleSetting.MaximumThreshold(CaptureMetric.Cpu) &&
                             Seconds is >= 1 and <= 300;

    internal CaptureRuleSetting EnabledRule => new(CaptureMetric.Cpu, true, Threshold, Seconds);
    internal static bool IsRequest(string prompt) => Request().IsMatch(prompt);
    internal static bool Supports(string prompt) => Cpu().IsMatch(prompt);

    internal static AiCaptureDraft? FromPrompt(string prompt)
    {
        var match = Condition().Match(prompt);
        return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                out var threshold) && int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture,
                out var seconds)
            ? new(threshold, seconds)
            : null;
    }

    internal static AiCaptureDraft Read(JsonElement root)
    {
        var properties = root.EnumerateObject().Select(property => property.Name).ToArray();
        if (properties.Length != 2 ||
            !root.TryGetProperty("threshold_percent", out var threshold) || threshold.ValueKind != JsonValueKind.Number ||
            !threshold.TryGetDouble(out var percent) || !root.TryGetProperty("duration_seconds", out var duration) ||
            duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out var seconds))
            throw new AiException(AiFailure.Response);

        var draft = new AiCaptureDraft(percent, seconds);
        return draft.IsValid ? draft : throw new AiException(AiFailure.Response);
    }

    internal static CaptureRuleSetting Current(AutoCapturePreferences settings) =>
        settings.Rules.FirstOrDefault(rule => rule.Metric == CaptureMetric.Cpu) ??
        CaptureRuleSetting.Defaults.First(rule => rule.Metric == CaptureMetric.Cpu);

    internal static bool RequiresPreferences(AutoCapturePreferences settings) =>
        !settings.Enabled && settings.Rules.Any(rule => rule.Metric != CaptureMetric.Cpu && rule.Enabled);

    internal static bool SameSettings(AutoCapturePreferences current, AutoCapturePreferences reviewed) =>
        current == (reviewed with { Rules = current.Rules }) && current.Rules.SequenceEqual(reviewed.Rules);

    internal AutoCapturePreferences Apply(AutoCapturePreferences settings)
    {
        var rule = EnabledRule;
        var rules = settings.Rules.Any(existing => existing.Metric == CaptureMetric.Cpu)
            ? settings.Rules.Select(existing => existing.Metric == CaptureMetric.Cpu ? rule : existing).ToArray()
            : [rule, .. settings.Rules];
        return settings with { Enabled = true, Rules = rules };
    }

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:can|could|would)\s+you\s+)?(?:(?:draft|suggest|propose|create|set up|add|enable|make)\b[^?.!]*\b(?:capture|incident)\b|(?:automatically\s+)?capture\b[^?.!]*\b(?:when|if|whenever)\b)", MatchOptions)]
    private static partial Regex Request();

    [GeneratedRegex(@"\b(?:cpu|processor)\b", MatchOptions)]
    private static partial Regex Cpu();

    [GeneratedRegex(@"\b(?:cpu|processor)(?:\s+(?:usage|utili[sz]ation))?\s+(?:(?:is|stays|goes|runs|remains)\s+)?(?:above|over|exceeds)\s+([0-9]+(?:\.[0-9]+)?)\s*(?:%|percent)\s+for\s+([0-9]+)\s*(?:seconds?|secs?|s)\b", MatchOptions)]
    private static partial Regex Condition();
}
