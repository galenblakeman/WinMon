using System.Text.RegularExpressions;

namespace WinMon.Ai;

internal static partial class AiCompoundRequest
{
    internal static AiSkillRequest[] Identify(string question)
    {
        var match = RunningApplication().Match(question);
        if (!match.Success || !NeedsSystemMetrics().IsMatch(question)) return [];
        var application = match.Groups["application"].Value;
        var system = InstalledMemory().IsMatch(question)
            ? AiDataSources.HardwareInfo : AiDataSources.CurrentReadings;
        return [new(AiDataSources.ProcessDetails, Application: application), new(system)];
    }

    [GeneratedRegex(@"\b(?:find|locate|identify)\s+(?:the\s+)?(?:running\s+)?(?<application>[\w.-]+\.exe)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RunningApplication();

    [GeneratedRegex(@"\b(?:system(?:-wide)?\s+cpu|totalPhysicalGiB|total\s+physical\s+(?:memory|ram)|" +
        @"(?:available|installed)\s+(?:physical\s+)?(?:memory|ram)|system\s+available\s+(?:memory|ram))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NeedsSystemMetrics();

    [GeneratedRegex(@"\binstalled\s+(?:physical\s+)?(?:memory|ram)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstalledMemory();
}
