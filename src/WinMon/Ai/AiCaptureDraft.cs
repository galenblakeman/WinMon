using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Preferences;

namespace WinMon.Ai;

internal sealed partial record AiCaptureDraft(CaptureMetric Metric, double Threshold, int Seconds, string Target = "")
{
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string CpuName = @"(?:cpu|processor)";
    private const string CpuLoadName = CpuName + @"(?:\s+(?:usage|utili[sz]ation|load))?";
    private const string CpuTemperatureName = CpuName + @"\s+temp(?:erature)?";
    private const string GpuTemperatureName = @"(?:gpu|graphics\s+card)\s+temp(?:erature)?";
    private const string CommitName = @"(?:memory\s+pressure|(?:memory\s+)?commit(?:ted)?(?:\s+(?:utili[sz]ation|memory|usage|charge|limit))?)";
    private const string PagingName = @"paging(?:\s+(?:reads?(?:\s*(?:/\s*sec|per\s+second))?|rate))?";
    private const string DiskLatencyName = @"(?:primary[\s-]+)?(?:disk|drive)\s+(?:latency|(?:average\s+)?response\s+time)";
    private const string ReservedName = @"app|application|executable|process|service|system|my|the|a|an|when|if|whenever|" +
        @"for|where|any|each|all|and|or|sustained|total|overall|on|of|by|named|called|capture|incident|rule|draft|" +
        @"suggest|propose|create|set|add|enable|make|automatic|your|our|its|their|average|peak|is|stays?|exceeds?|above|over";
    private const string Executable = @"(?<target>""[\p{L}\p{N}_][\p{L}\p{N}_.+@~() -]{0,254}""|" +
        "(?!(?:" + ReservedName + @")(?![\w.+@~-]))[\p{L}\p{N}_][\p{L}\p{N}_.+@~-]{0,254})(?![\w.+@~-])";
    private const string AppQualifier = @"(?:(?:the\s+)?(?:app(?:lication)?|executable)(?:\s+(?:named|called))?\s+)?";
    private const string NamedCpu = @"(?:" + CpuLoadName + @"\s+(?:for|of|used\s+by)\s+" + AppQualifier + Executable + "|" +
        Executable + @"(?:['’]s\s+|\s+)" + CpuLoadName + @"\b(?!\s+temp(?:erature)?\b))";
    private const string ThresholdNumber = @"(?<threshold>[0-9]+(?:\.[0-9]+)?)";
    private const string Percent = @"(?<percent>%|percent\b)";
    private const string NamedCpuUse = Executable + @"\s+(?:uses|consumes)\s+(?:more\s+than|over|above)\s+" +
        ThresholdNumber + @"\s*" + Percent + @"\s+" + CpuLoadName + @"\b";
    private const string MetricName = @"(?:(?<app>" + NamedCpu + @")|(?<cpuTemp>" + CpuTemperatureName + @")|" +
        @"(?<gpuTemp>" + GpuTemperatureName + @")|(?<disk>" + DiskLatencyName + @")|" +
        @"(?<commit>" + CommitName + @")|(?<paging>" + PagingName + @")|(?<cpu>" + CpuLoadName + @"))(?![\w.-])";
    private const string Duration = @"\s+for\s+(?<seconds>[0-9]+)\s*(?:seconds?|secs?|s)\b";

    private bool HasValidCondition => Metric is CaptureMetric.Cpu or CaptureMetric.CpuTemperature or
        CaptureMetric.GpuTemperature or CaptureMetric.PrimaryDiskLatency or CaptureMetric.CommitUtilizationPercent or
        CaptureMetric.PagingReadsPerSecond or CaptureMetric.ApplicationCpu &&
        double.IsFinite(Threshold) && Threshold >= 1 && Threshold <= CaptureRuleSetting.MaximumThreshold(Metric) &&
        Seconds is >= 1 and <= 300;

    internal bool IsValid => HasValidCondition &&
        (Metric == CaptureMetric.ApplicationCpu ? ExecutableName().IsMatch(Target) && !ReservedTarget().IsMatch(Target) : Target.Length == 0);

    internal CaptureRuleSetting EnabledRule => new(Metric, true, Threshold, Seconds) { Target = Target };
    internal static bool IsRequest(string prompt) => Request().IsMatch(prompt);

    internal static CaptureMetric? MetricFromPrompt(string prompt) => ScopeFromPrompt(prompt)?.Metric;

    internal static (CaptureMetric Metric, string Target)? ScopeFromPrompt(string prompt)
    {
        if (UnsupportedCondition().IsMatch(prompt)) return null;
        var mentions = MetricMention().Matches(prompt);
        if (mentions.Count != 1) return null;
        var match = mentions[0];
        if (match.Groups["target"].Success)
        {
            var target = match.Groups["target"].Value.Trim('"');
            return ExecutableName().IsMatch(target) && !ReservedTarget().IsMatch(target)
                ? (CaptureMetric.ApplicationCpu, target) : null;
        }
        if (NamedScopeHint().IsMatch(prompt)) return null;
        if (match.Groups["cpuTemp"].Success) return (CaptureMetric.CpuTemperature, "");
        if (match.Groups["gpuTemp"].Success) return (CaptureMetric.GpuTemperature, "");
        if (match.Groups["disk"].Success) return (CaptureMetric.PrimaryDiskLatency, "");
        if (match.Groups["commit"].Success) return (CaptureMetric.CommitUtilizationPercent, "");
        if (match.Groups["paging"].Success) return (CaptureMetric.PagingReadsPerSecond, "");
        return OtherMeasurement().IsMatch(prompt) ? null : (CaptureMetric.Cpu, "");
    }

    internal static AiCaptureDraft? FromPrompt(string prompt, CaptureMetric metric)
    {
        if (ScopeFromPrompt(prompt) is not { } scope || scope.Metric != metric) return null;
        var match = Condition().Match(prompt);
        if (!match.Success && metric == CaptureMetric.ApplicationCpu) match = AppUsageCondition().Match(prompt);
        var unit = metric switch
        {
            CaptureMetric.CpuTemperature or CaptureMetric.GpuTemperature => "celsius",
            CaptureMetric.PrimaryDiskLatency => "milliseconds",
            CaptureMetric.PagingReadsPerSecond => "reads",
            _ => "percent"
        };
        return match.Success && !match.NextMatch().Success && match.Groups[unit].Success &&
               ScopeFromPrompt(match.Groups["metric"].Value) == scope &&
               double.TryParse(match.Groups["threshold"].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                out var threshold) && int.TryParse(match.Groups["seconds"].Value, NumberStyles.None, CultureInfo.InvariantCulture,
                out var seconds)
            ? new(metric, threshold, seconds, scope.Target)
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
        return draft.HasValidCondition ? draft : throw new AiException(AiFailure.Response);
    }

    internal CaptureRuleSetting Current(AutoCapturePreferences settings) =>
        settings.Rules.FirstOrDefault(Matches) ??
        CaptureRuleSetting.Defaults.First(rule => rule.Metric == Metric) with { Target = Target };

    internal bool RequiresPreferences(AutoCapturePreferences settings) =>
        !settings.Enabled && settings.Rules.Any(rule => rule.Enabled && !Matches(rule));

    internal bool HasRoom(AutoCapturePreferences settings) =>
        Metric != CaptureMetric.ApplicationCpu || settings.Rules.Any(Matches) ||
        settings.Rules.Count(rule => rule.Metric == Metric && !string.IsNullOrWhiteSpace(rule.Target)) <
        AutoCapturePreferences.MaxTargetsPerMetric;

    internal bool SameScope(AiCaptureDraft other) =>
        Metric == other.Metric && string.Equals(Target, other.Target, StringComparison.OrdinalIgnoreCase);

    private bool Matches(CaptureRuleSetting rule) =>
        Metric == rule.Metric && (Metric != CaptureMetric.ApplicationCpu ||
            string.Equals(Target, rule.Target, StringComparison.OrdinalIgnoreCase));

    internal static bool SameSettings(AutoCapturePreferences current, AutoCapturePreferences reviewed) =>
        current == (reviewed with { Rules = current.Rules }) && current.Rules.SequenceEqual(reviewed.Rules);

    internal AutoCapturePreferences Apply(AutoCapturePreferences settings) =>
        settings with { Enabled = true, Rules = AutoCapturePreferences.WithRule(settings.Rules, EnabledRule) };

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:can|could|would)\s+you\s+)?(?:(?:draft|suggest|propose|create|set(?:\s+up)?|add|enable|make)\b[^?.!]*\b(?:capture|incident)\b|(?:automatically\s+)?capture\b[^?.!]*\b(?:when|if|whenever)\b)", MatchOptions)]
    private static partial Regex Request();

    [GeneratedRegex(@"\b(?:(?:secondary|second)[\s-]+(?:disk|drive)|(?:service|process)\s+" + CpuName +
        @")\b|\b[a-z]:|[/\\][\w.-]+\.exe\b|\b(?:below|under|less\s+than)\s+[0-9]|<\s*=?\s*[0-9]", MatchOptions)]
    private static partial Regex UnsupportedCondition();

    [GeneratedRegex(@"\.exe\b|\b(?:app(?:lication)?|executable|process|service)\s+" + CpuName + @"\b", MatchOptions)]
    private static partial Regex NamedScopeHint();

    [GeneratedRegex(@"^(?:" + ReservedName + ")$", MatchOptions)]
    private static partial Regex ReservedTarget();

    [GeneratedRegex(@"^[\p{L}\p{N}_](?:[\p{L}\p{N}_.+@~() -]{0,253}[\p{L}\p{N}_+@~)-])?$", MatchOptions)]
    private static partial Regex ExecutableName();

    [GeneratedRegex(@"\b(?:temp(?:erature)?|latency|response\s+time)\b", MatchOptions)]
    private static partial Regex OtherMeasurement();

    [GeneratedRegex(@"(?<![\w.])(?:" + NamedCpuUse + "|" + MetricName + ")", MatchOptions)]
    private static partial Regex MetricMention();

    [GeneratedRegex(@"(?<![\w.])(?<metric>" + MetricName +
        @")(?:\s+(?:(?:is|are|stays?|go(?:es)?|runs?|remains?)\s+)?(?:above|over|exceeds?)\s+|\s*>\s*)" +
        ThresholdNumber + @"\s*(?:" + Percent + @"|(?<celsius>°\s*c\b|(?:degrees?\s+)?celsius\b|c\b)|" +
        @"(?<milliseconds>ms\b|milliseconds?\b)|(?<reads>reads?\s*(?:/\s*s(?:ec)?|per\s+second)\b))" + Duration, MatchOptions)]
    private static partial Regex Condition();

    [GeneratedRegex(@"(?<![\w.])(?<metric>" + NamedCpuUse + ")" + Duration, MatchOptions)]
    private static partial Regex AppUsageCondition();
}
