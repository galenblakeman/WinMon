using System.Globalization;
using MonCore.Monitoring;
using WinMon.Resources;

namespace WinMon.Ai;

internal enum AiPromptField { None, RecentTime, Yesterday }

internal readonly record struct AiSuggestionContext(bool HasPortOwner, bool HasEarlierReadings, int? ListenerPort,
    string? Application = null, AiPromptSuggestion? Inspection = null);

internal sealed record AiPromptSuggestion(string Label, string? Template = null,
    AiPromptField Field = AiPromptField.None, AiPromptSuggestion[]? Children = null,
    string? DefaultValue = null, string? SecondValue = null)
{
    internal (string Text, int Start, int Length) CreatePrompt(DateTime localNow)
    {
        var template = Template!;
        var value = Field switch
        {
            AiPromptField.RecentTime => localNow.AddMinutes(-5).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            AiPromptField.Yesterday => localNow.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => DefaultValue
        };
        if (value is null) return (template, template.Length, 0);
        var firstField = template.IndexOf("{0}", StringComparison.Ordinal);
        var prefix = string.Format(CultureInfo.InvariantCulture, template[..firstField], value, SecondValue);
        return (string.Format(CultureInfo.InvariantCulture, template, value, SecondValue), prefix.Length, value.Length);
    }
}

internal static class AiPromptSuggestions
{
    internal static AiPromptSuggestion[] Catalog(AiSuggestionContext context = default)
    {
        var application = string.IsNullOrWhiteSpace(context.Application) ? Strings.AiSuggestionAppField : context.Application;
        var executable = AiProcessHistory.IsExecutable(application) ? application : Strings.AiSuggestionAppField;
        AiPromptSuggestion[] live =
        [
            new(Strings.AiSuggestionTopCpu, Strings.AiSuggestionTopCpuPrompt),
            new(Strings.AiSuggestionTopMemory, Strings.AiSuggestionTopMemoryPrompt),
            new(Strings.AiSuggestionTopGpu, Strings.AiSuggestionTopGpuPrompt),
            new(Strings.AiSuggestionSlowdown, Strings.AiSuggestionSlowdownPrompt),
            new(Strings.AiSuggestionMemory, Strings.AiSuggestionMemoryPrompt),
            new(Strings.AiSuggestionGpuMemory, Strings.AiSuggestionGpuMemoryPrompt),
            new(Strings.AiSuggestionGpuHeat, Strings.AiSuggestionGpuHeatPrompt),
            new(Strings.AiSuggestionDiskSpace, Strings.AiSuggestionDiskSpacePrompt),
            new(Strings.AiSuggestionHealth, Strings.AiSuggestionHealthPrompt),
            new(Strings.AiSuggestionHardware, Strings.AiSuggestionHardwarePrompt),
            new(Strings.AiSuggestionRunningApp, Strings.AiSuggestionRunningAppPrompt, DefaultValue: application)
        ];
        AiPromptSuggestion[] activity =
        [
            new(Strings.AiSuggestionTopApps, Strings.AiSuggestionTopAppsPrompt),
            new(Strings.AiSuggestionAppUsage, Strings.AiSuggestionAppUsagePrompt, DefaultValue: application),
            new(Strings.AiSuggestionServices, Strings.AiSuggestionServicesPrompt),
            new(Strings.AiSuggestionStartup, Strings.AiSuggestionStartupPrompt),
            new(Strings.AiSuggestionNetworkNow, Strings.AiSuggestionNetworkNowPrompt),
            new(Strings.AiSuggestionNetworkTraffic, Strings.AiSuggestionNetworkTrafficPrompt),
            new(Strings.AiSuggestionConnectionQuality, Strings.AiSuggestionConnectionQualityPrompt),
            new(Strings.AiSuggestionListener, Strings.AiSuggestionListenerPrompt,
                DefaultValue: context.ListenerPort?.ToString(CultureInfo.InvariantCulture) ?? Strings.AiSuggestionPortField),
            new(Strings.AiSuggestionTopIoApps, Strings.AiSuggestionTopIoAppsPrompt),
            new(Strings.AiSuggestionAppPorts, Strings.AiSuggestionAppPortsPrompt, DefaultValue: application),
            new(Strings.AiSuggestionSignature, Strings.AiSuggestionSignaturePrompt, DefaultValue: application),
            .. context.HasPortOwner ? new AiPromptSuggestion[]
                { new(Strings.AiSuggestionPreviousPid, Strings.AiSuggestionPreviousPidPrompt) } : []
        ];
        AiPromptSuggestion[] history =
        [
            new(Strings.AiSuggestionPastSlowdown, Strings.AiSuggestionPastSlowdownPrompt, AiPromptField.RecentTime),
            new(Strings.AiSuggestionVideoCall, Strings.AiSuggestionVideoCallPrompt),
            new(Strings.AiSuggestionPeaks, Strings.AiSuggestionPeaksPrompt),
            new(Strings.AiSuggestionHistoryDay, Strings.AiSuggestionHistoryDayPrompt),
            new(Strings.AiSuggestionCrashes, Strings.AiSuggestionCrashesPrompt, AiPromptField.Yesterday),
            new(Strings.AiSuggestionAppCrashes, Strings.AiSuggestionAppCrashesPrompt, DefaultValue: application),
            new(Strings.AiSuggestionSystemEvents, Strings.AiSuggestionSystemEventsPrompt),
            new(Strings.AiSuggestionProcessHistory, Strings.AiSuggestionProcessHistoryPrompt, DefaultValue: executable),
            new(Strings.AiSuggestionCpuChart, Strings.AiSuggestionCpuChartPrompt),
            new(Strings.AiSuggestionMemoryChart, Strings.AiSuggestionMemoryChartPrompt),
            new(Strings.AiSuggestionWeeklyCharts, Strings.AiSuggestionWeeklyChartsPrompt),
            new(Strings.AiSuggestionTemperatureCharts, Strings.AiSuggestionTemperatureChartsPrompt),
            new(Strings.AiSuggestionDiskLatencyChart, Strings.AiSuggestionDiskLatencyChartPrompt),
            new(Strings.AiSuggestionDiskCompare, Strings.AiSuggestionDiskComparePrompt),
            new(Strings.AiSuggestionLastTrigger, Strings.AiSuggestionLastTriggerPrompt),
            new(Strings.AiSuggestionSavedIncidents, Strings.AiSuggestionSavedIncidentsPrompt),
            new(Strings.AiSuggestionCompareIncidents, Strings.AiSuggestionCompareIncidentsPrompt)
        ];
        AiPromptSuggestion[] capture =
        [
            new(Strings.AiSuggestionRecord, Strings.AiRecordingPrompt, DefaultValue: "60"),
            new(Strings.AiSuggestionCaptureRules, Strings.AiSuggestionCaptureRulesPrompt),
            .. new[]
            {
                CaptureMetric.Cpu, CaptureMetric.PrimaryDiskLatency, CaptureMetric.CpuTemperature, CaptureMetric.GpuTemperature,
                CaptureMetric.CommitUtilizationPercent, CaptureMetric.PagingReadsPerSecond, CaptureMetric.ApplicationCpu
            }.Select(metric => CaptureRule(metric, executable)!),
            .. context.HasEarlierReadings ? new AiPromptSuggestion[]
                { new(Strings.AiSuggestionEarlierReadings, Strings.AiSuggestionEarlierReadingsPrompt) } : []
        ];

        return
        [
            live[3], capture[0], context.Inspection ?? AiInspectSelection.Process(null), history[3],
            new(Strings.AiSuggestionsPerformance, Children: live),
            new(Strings.AiSuggestionsActivity, Children: activity),
            new(Strings.AiSuggestionsHistory, Children: history),
            new(Strings.AiSuggestionsCapture, Children: capture),
            new(Strings.AiSuggestionsAll, Children: [.. live, .. activity, .. history, .. capture])
        ];
    }

    /// <summary>The editable capture rule prompt for a metric, or null when Ask AI cannot draft a rule for it.</summary>
    internal static AiPromptSuggestion? CaptureRule(CaptureMetric? metric, string? executable)
    {
        if (CaptureRuleSetting.Defaults.FirstOrDefault(rule => rule.Metric == metric) is not { } rule) return null;
        var threshold = rule.Threshold.ToString(CultureInfo.InvariantCulture);
        var seconds = rule.Seconds.ToString(CultureInfo.InvariantCulture);
        return metric switch
        {
            CaptureMetric.Cpu => Resource(Strings.AiSuggestionCpuRule, Strings.AiSuggestionCpuRulePrompt),
            CaptureMetric.PrimaryDiskLatency => Resource(Strings.AiSuggestionDiskRule, Strings.AiSuggestionDiskRulePrompt),
            CaptureMetric.CpuTemperature => Resource(Strings.AiSuggestionTemperatureRule, Strings.AiSuggestionTemperatureRulePrompt),
            CaptureMetric.GpuTemperature => Resource(Strings.AiSuggestionGpuRule, Strings.AiSuggestionGpuRulePrompt),
            CaptureMetric.CommitUtilizationPercent => Resource(Strings.AiSuggestionCommitRule, Strings.AiSuggestionCommitRulePrompt),
            CaptureMetric.PagingReadsPerSecond => Resource(Strings.AiSuggestionPagingRule, Strings.AiSuggestionPagingRulePrompt),
            CaptureMetric.ApplicationCpu when executable == Strings.AiSuggestionAppField || AiProcessHistory.IsExecutable(executable) =>
                new(Strings.AiSuggestionAppCpuRule, string.Format(CultureInfo.InvariantCulture,
                    Strings.AiSuggestionAppCpuRulePrompt, "{0}", threshold, seconds), DefaultValue: executable),
            _ => null
        };

        AiPromptSuggestion Resource(string label, string prompt) => new(label, prompt, DefaultValue: threshold, SecondValue: seconds);
    }
}
