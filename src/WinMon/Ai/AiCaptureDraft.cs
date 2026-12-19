using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Preferences;

namespace WinMon.Ai;

internal sealed partial record AiCaptureDraft(CaptureMetric Metric, double Threshold, int Seconds)
{
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string CpuName = @"(?:cpu|processor)";
    private const string CpuTemperatureName = CpuName + @"\s+temp(?:erature)?";
    private const string DiskLatencyName = @"(?:primary[\s-]+)?(?:disk|drive)\s+(?:latency|(?:average\s+)?response\s+time)";

    internal bool IsValid => Metric is CaptureMetric.Cpu or CaptureMetric.CpuTemperature or CaptureMetric.PrimaryDiskLatency &&
                             double.IsFinite(Threshold) && Threshold >= 1 &&
                             Threshold <= CaptureRuleSetting.MaximumThreshold(Metric) &&
                             Seconds is >= 1 and <= 300;

    internal CaptureRuleSetting EnabledRule => new(Metric, true, Threshold, Seconds);
    internal static bool IsRequest(string prompt) => Request().IsMatch(prompt);

    internal static CaptureMetric? MetricFromPrompt(string prompt)
    {
        if (UnsupportedCondition().IsMatch(prompt)) return null;
        var temperature = CpuTemperature().IsMatch(prompt);
        var diskLatency = DiskLatency().IsMatch(prompt);
        if ((temperature || diskLatency) && (temperature && diskLatency || CpuLoad().IsMatch(prompt))) return null;
        if (temperature) return CaptureMetric.CpuTemperature;
        if (diskLatency) return CaptureMetric.PrimaryDiskLatency;
        return Cpu().IsMatch(prompt) && !OtherMeasurement().IsMatch(prompt) ? CaptureMetric.Cpu : null;
    }

    internal static AiCaptureDraft? FromPrompt(string prompt, CaptureMetric metric)
    {
        var match = Condition().Match(prompt);
        var unit = metric switch
        {
            CaptureMetric.CpuTemperature => "celsius",
            CaptureMetric.PrimaryDiskLatency => "milliseconds",
            _ => "percent"
        };
        return match.Success && !match.NextMatch().Success && match.Groups[unit].Success &&
               MetricFromPrompt(match.Groups["metric"].Value) == metric &&
               double.TryParse(match.Groups["threshold"].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                out var threshold) && int.TryParse(match.Groups["seconds"].Value, NumberStyles.None, CultureInfo.InvariantCulture,
                out var seconds)
            ? new(metric, threshold, seconds)
            : null;
    }

    internal static AiCaptureDraft Read(JsonElement root, CaptureMetric metric)
    {
        var properties = root.EnumerateObject().Select(property => property.Name).ToArray();
        if (properties.Length != 2 ||
            !root.TryGetProperty("threshold", out var threshold) || threshold.ValueKind != JsonValueKind.Number ||
            !threshold.TryGetDouble(out var value) || !root.TryGetProperty("duration_seconds", out var duration) ||
            duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out var seconds))
            throw new AiException(AiFailure.Response);

        var draft = new AiCaptureDraft(metric, value, seconds);
        return draft.IsValid ? draft : throw new AiException(AiFailure.Response);
    }

    internal CaptureRuleSetting Current(AutoCapturePreferences settings) =>
        settings.Rules.FirstOrDefault(rule => rule.Metric == Metric) ??
        CaptureRuleSetting.Defaults.First(rule => rule.Metric == Metric);

    internal bool RequiresPreferences(AutoCapturePreferences settings) =>
        !settings.Enabled && settings.Rules.Any(rule => rule.Metric != Metric && rule.Enabled);

    internal static bool SameSettings(AutoCapturePreferences current, AutoCapturePreferences reviewed) =>
        current == (reviewed with { Rules = current.Rules }) && current.Rules.SequenceEqual(reviewed.Rules);

    internal AutoCapturePreferences Apply(AutoCapturePreferences settings)
    {
        var rule = EnabledRule;
        var rules = settings.Rules.Any(existing => existing.Metric == Metric)
            ? settings.Rules.Select(existing => existing.Metric == Metric ? rule : existing).ToArray()
            : [rule, .. settings.Rules];
        return settings with { Enabled = true, Rules = rules };
    }

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:can|could|would)\s+you\s+)?(?:(?:draft|suggest|propose|create|set(?:\s+up)?|add|enable|make)\b[^?.!]*\b(?:capture|incident)\b|(?:automatically\s+)?capture\b[^?.!]*\b(?:when|if|whenever)\b)", MatchOptions)]
    private static partial Regex Request();

    [GeneratedRegex(@"\b" + CpuName + @"\b", MatchOptions)]
    private static partial Regex Cpu();

    [GeneratedRegex(@"\b" + CpuTemperatureName + @"\b", MatchOptions)]
    private static partial Regex CpuTemperature();

    [GeneratedRegex(@"\b" + DiskLatencyName + @"\b", MatchOptions)]
    private static partial Regex DiskLatency();

    [GeneratedRegex(@"\b(?:(?:secondary|second)[\s-]+(?:disk|drive)|(?:app|process|service)\s+" + CpuName +
        @")\b|\b[a-z]:|\b(?:below|under|less\s+than)\s+[0-9]|<\s*=?\s*[0-9]", MatchOptions)]
    private static partial Regex UnsupportedCondition();

    [GeneratedRegex(@"\b" + CpuName + @"(?:\s+(?:usage|utili[sz]ation)\b|\s*(?:>|(?:\s+(?:stays|is|runs))?\s+(?:above|over|exceeds)\b))", MatchOptions)]
    private static partial Regex CpuLoad();

    [GeneratedRegex(@"\b(?:temp(?:erature)?|latency|response\s+time)\b", MatchOptions)]
    private static partial Regex OtherMeasurement();

    [GeneratedRegex(@"\b(?<metric>" + CpuTemperatureName + "|" + DiskLatencyName + "|" + CpuName +
        @"(?:\s+(?:usage|utili[sz]ation))?)(?:\s+(?:(?:is|stays|goes|runs|remains)\s+)?(?:above|over|exceeds)\s+|\s*>\s*)" +
        @"(?<threshold>[0-9]+(?:\.[0-9]+)?)\s*(?:(?<percent>%|percent\b)|(?<celsius>°\s*c\b|(?:degrees?\s+)?celsius\b|c\b)|(?<milliseconds>ms\b|milliseconds?\b))" +
        @"\s+for\s+(?<seconds>[0-9]+)\s*(?:seconds?|secs?|s)\b", MatchOptions)]
    private static partial Regex Condition();
}
