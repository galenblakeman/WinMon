using System.Globalization;
using MonCore.Monitoring;
using WinMon.Resources;

namespace WinMon.Ai;

internal enum AiPromptField { None, App, Port, RecentTime, Yesterday }

internal sealed record AiPromptSuggestion(string Label, string? Template = null,
    AiPromptField Field = AiPromptField.None, AiPromptSuggestion[]? Children = null)
{
    internal (string Text, int Start, int Length) CreatePrompt(DateTime localNow)
    {
        var template = Template!;
        var value = Field switch
        {
            AiPromptField.App => Strings.AiSuggestionAppField,
            AiPromptField.Port => Strings.AiSuggestionPortField,
            AiPromptField.RecentTime => localNow.AddMinutes(-5).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            AiPromptField.Yesterday => localNow.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => null
        };
        return value is null
            ? (template, template.Length, 0)
            : (Strings.Format(template, value), template.IndexOf("{0}", StringComparison.Ordinal), value.Length);
    }
}

internal static class AiPromptSuggestions
{
    internal static AiPromptSuggestion[] Catalog()
    {
        AiPromptSuggestion[] live =
        [
            new(Strings.AiSuggestionTopCpu, Strings.AiSuggestionTopCpuPrompt),
            new(Strings.AiSuggestionSlowdown, Strings.AiSuggestionSlowdownPrompt),
            new(Strings.AiSuggestionMemory, Strings.AiSuggestionMemoryPrompt),
            new(Strings.AiSuggestionGpuMemory, Strings.AiSuggestionGpuMemoryPrompt),
            new(Strings.AiSuggestionDiskSpace, Strings.AiSuggestionDiskSpacePrompt),
            new(Strings.AiSuggestionHealth, Strings.AiSuggestionHealthPrompt),
            new(Strings.AiSuggestionHardware, Strings.AiSuggestionHardwarePrompt),
            new(Strings.AiSuggestionRunningApp, Strings.AiSuggestionRunningAppPrompt, AiPromptField.App)
        ];
        AiPromptSuggestion[] activity =
        [
            new(Strings.AiSuggestionTopApps, Strings.AiSuggestionTopAppsPrompt),
            new(Strings.AiSuggestionAppUsage, Strings.AiSuggestionAppUsagePrompt, AiPromptField.App),
            new(Strings.AiSuggestionServices, Strings.AiSuggestionServicesPrompt),
            new(Strings.AiSuggestionStartup, Strings.AiSuggestionStartupPrompt),
            new(Strings.AiSuggestionNetworkTraffic, Strings.AiSuggestionNetworkTrafficPrompt),
            new(Strings.AiSuggestionConnectionQuality, Strings.AiSuggestionConnectionQualityPrompt),
            new(Strings.AiSuggestionListener, Strings.AiSuggestionListenerPrompt, AiPromptField.Port),
            new(Strings.AiSuggestionPreviousPid, Strings.AiSuggestionPreviousPidPrompt)
        ];
        AiPromptSuggestion[] history =
        [
            new(Strings.AiSuggestionDiskHistory, Strings.AiSuggestionDiskHistoryPrompt, AiPromptField.RecentTime),
            new(Strings.AiSuggestionPeaks, Strings.AiSuggestionPeaksPrompt),
            new(Strings.AiSuggestionHistoryDay, Strings.AiSuggestionHistoryDayPrompt),
            new(Strings.AiSuggestionCrashes, Strings.AiSuggestionCrashesPrompt, AiPromptField.Yesterday),
            new(Strings.AiSuggestionAppCrashes, Strings.AiSuggestionAppCrashesPrompt, AiPromptField.App),
            new(Strings.AiSuggestionTemperatureHistory, Strings.AiSuggestionTemperatureHistoryPrompt, AiPromptField.RecentTime)
        ];
        var diskRule = CaptureRuleSetting.Defaults.First(rule => rule.Metric == CaptureMetric.PrimaryDiskLatency);
        AiPromptSuggestion[] capture =
        [
            new(Strings.AiSuggestionCpuRule, Strings.AiSuggestionCpuRulePrompt),
            new(Strings.AiSuggestionDiskRule, string.Format(CultureInfo.InvariantCulture,
                Strings.AiSuggestionDiskRulePrompt, diskRule.Threshold, diskRule.Seconds)),
            new(Strings.AiSuggestionEarlierReadings, Strings.AiSuggestionEarlierReadingsPrompt)
        ];

        return
        [
            live[1], live[4], history[2],
            new(Strings.AiSuggestionsPerformance, Children: live),
            new(Strings.AiSuggestionsActivity, Children: activity),
            new(Strings.AiSuggestionsHistory, Children: history),
            new(Strings.AiSuggestionsCapture, Children: capture),
            new(Strings.AiSuggestionsAll, Children: [.. live, .. activity, .. history, .. capture])
        ];
    }
}
