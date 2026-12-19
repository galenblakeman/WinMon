using System.Globalization;
using System.Text.RegularExpressions;

namespace WinMon.Ai;

internal static partial class AiDataIntent
{
    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    internal static string[] Split(string question) => FollowUpQuestion().Split(question);

    internal static AiSkillRequest[] IdentifyRequests(string question)
    {
        var parts = Split(question);
        if (parts.Length > AiDataTool.MaxCalls) return [];
        var requests = parts.Select(Identify).ToArray();
        return requests.Any(request => request.Sources == AiDataSources.None) ? [] : requests.Distinct().ToArray();
    }

    // Route clear questions even when a small local model does not issue a tool call.
    internal static AiSkillRequest Identify(string question)
    {
        if (CrashQuestion().IsMatch(question)) return new(AiDataSources.AppCrashes);
        if (TryHistoryQuestion(question) is { } time)
            return new(AiDataSources.History, HistoryTime: time);
        if (ExplicitHistoryQuestion().IsMatch(question) && AiQuestionRange.MentionsTime(question))
            return new(AiDataSources.History);
        if (HardwareQuestion().IsMatch(question)) return new(AiDataSources.HardwareInfo);
        if (HealthQuestion().IsMatch(question)) return new(AiDataSources.SystemHealth);
        if (!DirectQuestion().IsMatch(question)) return default;
        if (NetworkRanking().IsMatch(question))
            return new(AiDataSources.NetworkTraffic,
                NetworkTotals().IsMatch(question) ? AiSkillMetric.NetworkTotal : AiSkillMetric.NetworkRate);
        var metric = Memory().IsMatch(question) ? AiSkillMetric.Memory :
            Gpu().IsMatch(question) ? AiSkillMetric.Gpu : Io().IsMatch(question) ? AiSkillMetric.Io : AiSkillMetric.Cpu;
        var period = Period(question);
        var live = LiveReadings().IsMatch(question) ||
                   CurrentTime().IsMatch(question) && ResourceQuestion().IsMatch(question);
        var ranked = AppRanking().IsMatch(question);
        if (ranked && period == AiUsagePeriod.Session &&
            (CurrentTime().IsMatch(question) || LiveRanking().IsMatch(question) || metric == AiSkillMetric.Memory))
            live = true;
        var usage = metric != AiSkillMetric.Memory &&
                    (UsageTotals().IsMatch(question) || ranked && (!live || period != AiUsagePeriod.Session));
        var sources = (live ? AiDataSources.LivePerformance : AiDataSources.None) |
                      (usage ? AiDataSources.AppUsage : AiDataSources.None);
        return new AiSkillRequest(sources, metric, usage ? period : AiUsagePeriod.Session);
    }

    private static string? TryHistoryQuestion(string question)
    {
        if (!HistoryQuestion().IsMatch(question)) return null;
        var match = HistoryClock().Match(question);
        if (!match.Success) return null;
        var hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        var marker = match.Groups["marker"].Value;
        if (marker.Length > 0)
        {
            if (hour is < 1 or > 12) return null;
            hour = hour % 12 + (marker.Equals("p", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        }

        var time = hour.ToString("00", CultureInfo.InvariantCulture) + ":" + match.Groups["minute"].Value;
        var date = HistoryDate().Match(question);
        if (date.Success) return $"{date.Value}T{time}";
        return Yesterday().IsMatch(question) ? $"yesterday {time}" : time;
    }

    private static AiUsagePeriod Period(string question)
    {
        if (LastSevenDays().IsMatch(question)) return AiUsagePeriod.LastSevenDays;
        if (ThisWeek().IsMatch(question)) return AiUsagePeriod.ThisWeek;
        if (Yesterday().IsMatch(question)) return AiUsagePeriod.Yesterday;
        return Today().IsMatch(question) ? AiUsagePeriod.Today : AiUsagePeriod.Session;
    }

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:how busy|how much|what is|what are|what['’]s|what percent(?:age)?|(?:what|which) (?:apps?|applications?|process(?:es)?|programs?)|show|pull|get|check|report|can you|summarize|analy[sz]e|compare|rank|list)\b", IgnoreCase)]
    private static partial Regex DirectQuestion();

    [GeneratedRegex(@"\?\s+(?=\S)|(?:,\s*|\s+)and\s+(?=(?:is|are|did|which|what|how|show|check|list)\b)", IgnoreCase)]
    private static partial Regex FollowUpQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:which|what|did|have any|has any)\s+(?:(?:any|my)\s+)?(?:apps?|applications?|programs?)\b[^?!.]*\bcrash(?:ed|es|ing)?\b|(?:do you see|were there|have there been|show(?: me)?|list|check(?: for)?|summari[sz]e|find|any)\s+(?:(?:any|recent|recorded|app(?:lication)?s?|program)\s+)*crashes\b)", IgnoreCase)]
    private static partial Regex CrashQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:is|are)\s+(?:(?:my|the|this)\s+)?(?:(?:disk|drive|ssd|hdd|storage)\s+(?:slow|lagging)|(?:cpu|processor)\s+(?:hot|overheating))\b|how hot is\s+(?:(?:my|the|this)\s+)?(?:cpu|processor)\b|(?:(?:what is|what['’]s)\s+(?:my\s+|the current\s+)|(?:show(?: me)?|check|report|get)\s+(?:(?:my|the|current)\s+)*)(?:disk (?:latency|response time)|(?:cpu|processor) temperature|system health)\b)", IgnoreCase)]
    private static partial Regex HealthQuestion();

    [GeneratedRegex(@"\b(?:what happened|(?:recorded|recording|capture|history|readings)\b|what was (?:using|happening|running)|what were (?:the|my)|how busy (?:was|were)|which (?:apps|processes) (?:were|used))\b", IgnoreCase)]
    private static partial Regex HistoryQuestion();

    [GeneratedRegex(@"\b(?:what happened|what was happening|history|recorded readings)\b", IgnoreCase)]
    private static partial Regex ExplicitHistoryQuestion();

    [GeneratedRegex(@"(?<![\d:])(?<hour>[01]?[0-9]|2[0-3]):(?<minute>[0-5][0-9])(?:\s*(?<marker>[ap])\.?\s*m\.?(?!\w))?(?![\w:])", IgnoreCase)]
    private static partial Regex HistoryClock();

    [GeneratedRegex(@"(?<![0-9])[0-9]{4}-[0-9]{2}-[0-9]{2}(?![0-9])", IgnoreCase)]
    private static partial Regex HistoryDate();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:show|list|pull|get|summari[sz]e)\s+(?:me\s+)?(?:my\s+)?hardware (?:info(?:rmation)?|spec(?:ification)?s?)\b|(?:what|which|show|list|can you)\b[^?.!]*\b(?:my|this)\s+(?:computer|pc|machine)(?:['’]s)?\s+(?:hardware|specs)\b|(?:what|which) (?:cpu|processor|gpu|graphics card|motherboard)\s+(?:do I have|is installed)\b|how much (?:ram|memory)\s+(?:is installed|do I have)\b)", IgnoreCase)]
    private static partial Regex HardwareQuestion();

    [GeneratedRegex(@"\b(?:apps?|applications?|process(?:es)?|programs?)\b[^?.!]*\b(?:(?:sending|sent)\s+or\s+(?:receiving|received)|(?:receiving|received)\s+or\s+(?:sending|sent)|network (?:traffic|data|bandwidth)|bandwidth|upload\w*|download\w*|(?:sending|receiving|sent|received)\s+(?:the most|data|bytes|traffic))\b|\b(?:network traffic|upload\w*|download\w*|bandwidth)\b[^?.!]*\b(?:by|per|for)\s+(?:apps?|process(?:es)?|programs?)\b", IgnoreCase)]
    private static partial Regex NetworkRanking();

    [GeneratedRegex(@"\b(?:totals?|total bytes|sent|received|uploaded|downloaded|since start|(?:last|past|previous) \w+ min(?:ute)?s?|since (?:the )?(?:session start|winmon started|monitoring started))\b", IgnoreCase)]
    private static partial Regex NetworkTotals();

    [GeneratedRegex(@"\b(?:(?:current|live)\s+(?:(?:system|pc|winmon|resource)\s+)?readings|live performance)\b", IgnoreCase)]
    private static partial Regex LiveReadings();

    [GeneratedRegex(@"\b(?:right now|currently|current|at the moment)\b", IgnoreCase)]
    private static partial Regex CurrentTime();

    [GeneratedRegex(@"\b(?:my pc|this pc|my computer|this computer|my machine|this machine|cpu|memory|ram|disk|network|gpu|i/o)\b", IgnoreCase)]
    private static partial Regex ResourceQuestion();

    [GeneratedRegex(@"\b(?:what(?:['’]s| is)|(?:which|what)\s+(?:apps?|applications?|process(?:es)?))\b[^?.!]*\b(?:using|used|consumed)\b[^?.!]*\b(?:most|highest)\b|\b(?:top|busiest)\s+(?:\d+\s+)?(?:apps?|applications?|process(?:es)?)\b", IgnoreCase)]
    private static partial Regex AppRanking();

    [GeneratedRegex(@"\b(?:is\s+using|are\s+using|what['’]s\s+using|(?:top|busiest)\s+(?:\d+\s+)?processes)\b", IgnoreCase)]
    private static partial Regex LiveRanking();

    [GeneratedRegex(@"\b(?:app(?:lication)? usage|usage totals|per-app totals|total cpu time|total gpu time)\b", IgnoreCase)]
    private static partial Regex UsageTotals();

    [GeneratedRegex(@"\b(?:memory|ram)\b", IgnoreCase)]
    private static partial Regex Memory();
    [GeneratedRegex(@"\bgpu\b", IgnoreCase)]
    private static partial Regex Gpu();
    [GeneratedRegex(@"\b(?:disk|i/o)\b", IgnoreCase)]
    private static partial Regex Io();
    [GeneratedRegex(@"\btoday\b", IgnoreCase)]
    private static partial Regex Today();
    [GeneratedRegex(@"\byesterday\b", IgnoreCase)]
    private static partial Regex Yesterday();
    [GeneratedRegex(@"\bthis week\b", IgnoreCase)]
    private static partial Regex ThisWeek();
    [GeneratedRegex(@"\b(?:last|past) (?:7|seven) days\b", IgnoreCase)]
    private static partial Regex LastSevenDays();
}
