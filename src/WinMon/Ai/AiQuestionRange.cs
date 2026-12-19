using System.Globalization;
using System.Text.RegularExpressions;

namespace WinMon.Ai;

/// <summary>Resolves supported Ask AI time ranges from the user's question before a skill reads data.</summary>
internal readonly record struct AiQuestionRange(string? HistoryTime = null, DateTimeOffset? CrashStart = null,
    DateTimeOffset? CrashEnd = null, int? NetworkSeconds = null, DateTimeOffset? ProbeStart = null,
    DateTimeOffset? ProbeEnd = null, DateTimeOffset? SlowdownTime = null)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex CalendarDate = new(@"(?<!\d)\d{4}-\d{2}-\d{2}(?!\d)", Options);
    private static readonly Regex RelativeDate = new(@"\b(today|yesterday)\b", Options);
    private static readonly Regex Clock = new(
        @"(?<![\d:])(?<hour>[01]?[0-9]|2[0-3]):(?<minute>[0-5][0-9])(?:\s*(?<marker>[ap])\.?\s*m\.?(?!\w))?(?![\w:])", Options);
    private static readonly Regex LastDay = new(@"\b(?:last|past|previous)\s+(?:24\s*hours?|(?:one|1)\s+day|day)\b", Options);
    private static readonly Regex UsageTime = new(
        $@"{LastDay}|(?<yesterday>\b(?:yesterday|(?:last|previous)\s+calendar\s+day)\b)|" +
        @"(?<today>\btoday\b)|(?<week>\bthis week\b)|(?<sevenDays>\b(?:last|past)\s+(?:7|seven)\s+days\b)|" +
        @"(?<session>\b(?:this session|since\s+(?:(?:the\s+)?(?:start|session start)|(?:WinMon|monitoring)\s+started))\b)",
        Options);
    private static readonly Regex NetworkDuration = new(
        @"\b(?:last|past|previous)\s+(?<minutes>[0-9]+|one|five|ten|fifteen|twenty|thirty)\s+min(?:ute)?s?\b", Options);
    private static readonly Regex NetworkSession = new(@"\bsince\s+(?:(?:the\s+)?(?:start|session start)|(?:WinMon|monitoring) started)\b", Options);
    private static readonly Regex ProbeClockWindow = new(
        @"\b(?:from|between)\s+(?<start>(?:[01][0-9]|2[0-3]):[0-5][0-9])\s+(?:to|and)\s+(?<end>(?:[01][0-9]|2[0-3]):[0-5][0-9])\b", Options);
    private static readonly Regex EventRelativePeriod = new(@"\b(?:during|while|when)\b", Options);
    private static readonly Regex OtherTime = new(
        @"\b(?:today|yesterday|tomorrow|tonight|(?:last|past|previous|next|this)\s+(?:\d+|\w+\s+(?:seconds?|minutes?|hours?|days?|weeks?|months?|years?)|seconds?|minutes?|hours?|days?|weeks?|months?|years?|morning|afternoon|evening|night)|" +
        @"(?:mon(?:day)?|tue(?:s(?:day)?)?|wed(?:nesday)?|thu(?:rs(?:day)?)?|fri(?:day)?|sat(?:urday)?|sun(?:day)?)|" +
        @"(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)(?:uary|ruary|ch|il|e|y|ust|tember|ober|ember)?|" +
        @"morning|afternoon|evening|night|noon|midnight|ago|since|until|before|after|between|from\s+(?=\d)|UTC|GMT|[ECMP][SD]T|CET|CEST|IST)\b|" +
        @"\d{1,4}[-/]\d{1,2}(?:[-/]\d{1,4})?|\d{1,2}:\d{2}|\b\d+\s*(?:seconds?|minutes?|hours?|days?|weeks?|months?|years?)\b|\b\d{1,2}\s*(?:a|p)\.?\s*m\.?(?!\w)|(?<=[\dT])(?:Z\b|[+-]\d{2}:?\d{2}\b)", Options);

    internal static bool MentionsTime(string question) => OtherTime.IsMatch(question);

    internal static AiUsagePeriod? UsagePeriod(string question)
    {
        var periods = UsageTime.Matches(question);
        if (periods.Count > 1 || OtherTime.IsMatch(UsageTime.Replace(question, " "))) return null;
        if (periods.Count == 0 || periods[0].Groups["session"].Success) return AiUsagePeriod.Session;
        var period = periods[0];
        if (period.Groups["yesterday"].Success) return AiUsagePeriod.Yesterday;
        if (period.Groups["today"].Success) return AiUsagePeriod.Today;
        if (period.Groups["week"].Success) return AiUsagePeriod.ThisWeek;
        return period.Groups["sevenDays"].Success ? AiUsagePeriod.LastSevenDays : AiUsagePeriod.Last24Hours;
    }

    /// <summary>Returns null when the requested range needs clarification.</summary>
    internal static AiQuestionRange? Resolve(AiSkillRequest request, string prompt, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (request.Sources.HasFlag(AiDataSources.AppUsage))
        {
            var usageClauses = AiDataIntent.Split(prompt).Select(part => (Text: part, Request: AiDataIntent.Identify(part)))
                .Where(part => part.Request.Sources.HasFlag(AiDataSources.AppUsage)).ToArray();
            var matching = usageClauses.Where(part => part.Request.Period == request.Period &&
                part.Request.Metric == request.Metric).ToArray();
            if (matching.Length == 1) usageClauses = matching;
            if (usageClauses.Length > 1) return null;
            var usageQuestion = usageClauses.Length == 1 ? usageClauses[0].Text : prompt;
            var period = UsagePeriod(usageQuestion);
            return period == request.Period ||
                   usageClauses.Length == 0 && period == AiUsagePeriod.Session && !UsageTime.IsMatch(usageQuestion)
                ? new AiQuestionRange()
                : null;
        }
        if (request.Sources is not (AiDataSources.History or AiDataSources.AppCrashes or AiDataSources.NetworkTraffic
            or AiDataSources.NetworkReliability or AiDataSources.Slowdown or AiDataSources.SystemHealth
            or AiDataSources.DiskCapacity or AiDataSources.MemoryPressure or AiDataSources.GpuMemory))
            return new AiQuestionRange();

        var parts = AiDataIntent.Split(prompt);
        // Prefer the clause that independently named this skill. For model-only routing, use the whole question.
        var matches = parts.Select(part => (Text: part, Request: AiDataIntent.Identify(part)))
            .Where(part => part.Request.Sources == request.Sources).ToArray();
        if (request.Sources is AiDataSources.SystemHealth or AiDataSources.DiskCapacity or
            AiDataSources.MemoryPressure or AiDataSources.GpuMemory)
            return matches.Length > 0 || !MentionsTime(prompt) ? new AiQuestionRange() : null;
        var exact = matches.Where(part => part.Request == request).ToArray();
        if (exact.Length == 1) matches = exact;
        if (matches.Length > 1) return null;
        var question = matches.Length == 1 ? matches[0].Text : prompt;
        return request.Sources switch
        {
            AiDataSources.History when request.Period == AiUsagePeriod.Last24Hours =>
                UsagePeriod(question) == AiUsagePeriod.Last24Hours ? new AiQuestionRange() : null,
            AiDataSources.History => ResolveHistory(question),
            AiDataSources.AppCrashes => ResolveCrashes(question, now, zone),
            AiDataSources.NetworkReliability => ResolveReliability(question, now, zone),
            AiDataSources.Slowdown => ResolveSlowdown(question, now, zone),
            _ => ResolveNetwork(question, request.Metric)
        };
    }

    private static AiQuestionRange? ResolveHistory(string question)
    {
        var clocks = Clock.Matches(question);
        if (clocks.Count != 1) return null;
        var clock = clocks[0];
        var hour = int.Parse(clock.Groups["hour"].Value, CultureInfo.InvariantCulture);
        var marker = clock.Groups["marker"].Value;
        if (marker.Length > 0)
        {
            if (hour is < 1 or > 12) return null;
            hour = hour % 12 + (marker.Equals("p", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        }

        var clockText = FormattableString.Invariant($"{hour:00}:{clock.Groups["minute"].Value}");
        var withoutClock = question.Remove(clock.Index, clock.Length).Insert(clock.Index, " ");
        if (!TryDate(withoutClock, out var date, out var relative, out var rest) ||
            OtherTime.IsMatch(rest) || Regex.IsMatch(question[(clock.Index + clock.Length)..], @"^\s*(?:Z\b|[+-]\d{2}:?\d{2}\b)", Options))
            return null;

        return (date, relative) switch
        {
            ({ } day, "") => new(HistoryTime: FormattableString.Invariant($"{day:yyyy-MM-dd}T{clockText}")),
            (null, "today") => new(HistoryTime: clockText),
            (null, "yesterday") => new(HistoryTime: $"yesterday {clockText}"),
            _ => null
        };
    }

    private static AiQuestionRange? ResolveCrashes(string question, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!TryDate(question, out var date, out var relative, out var rest)) return null;
        var rolling = LastDay.Matches(rest);
        if (rolling.Count > 1 || rolling.Count == 1 && (date is not null || relative.Length > 0) ||
            OtherTime.IsMatch(LastDay.Replace(rest, " ")))
            return null;

        now = now.ToUniversalTime();
        if (date is null && relative.Length == 0) return new(CrashStart: now.AddHours(-24), CrashEnd: now);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        if (relative == "yesterday" && today == DateOnly.MinValue) return null;
        var day = date ?? (relative == "yesterday" ? today.AddDays(-1) : today);
        if (day > today || day == DateOnly.MinValue || day == DateOnly.MaxValue) return null;
        var start = LocalMidnight(day, zone);
        var end = day == today ? now : LocalMidnight(day.AddDays(1), zone);
        return start is not null && end > start ? new(CrashStart: start, CrashEnd: end) : null;
    }

    private static DateTimeOffset? LocalMidnight(DateOnly day, TimeZoneInfo zone)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        return zone.IsInvalidTime(midnight) || zone.IsAmbiguousTime(midnight)
            ? null : new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
    }

    private static AiQuestionRange? ResolveSlowdown(string question, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!OtherTime.IsMatch(question)) return new AiQuestionRange();
        if (ResolveHistory(question)?.HistoryTime is not { } time ||
            !AiHistorySkill.TryResolveCenter(time, now, zone, out var center)) return null;
        return center <= now ? new(SlowdownTime: center) : null;
    }

    private static AiQuestionRange? ResolveReliability(string question, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!TryDate(question, out var date, out var relative, out var rest)) return null;
        var windows = ProbeClockWindow.Matches(rest);
        if (windows.Count == 0 && date is null && relative.Length == 0)
        {
            var rolling = ResolveNetwork(question, AiSkillMetric.NetworkTotal, reliability: true);
            return rolling?.NetworkSeconds is null && EventRelativePeriod.IsMatch(question) ? null : rolling;
        }
        if (windows.Count != 1 || OtherTime.IsMatch(ProbeClockWindow.Replace(rest, " "))) return null;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var day = date ?? (relative == "yesterday" ? today.AddDays(-1) : today);
        var window = windows[0];
        var start = FormattableString.Invariant($"{day:yyyy-MM-dd}T{window.Groups["start"].Value}");
        var end = FormattableString.Invariant($"{day:yyyy-MM-dd}T{window.Groups["end"].Value}");
        return AiHistorySkill.TryResolveCenter(start, now, zone, out var first) &&
               AiHistorySkill.TryResolveCenter(end, now, zone, out var last) &&
               last > first && last <= now
            ? new(ProbeStart: first, ProbeEnd: last)
            : null;
    }

    private static AiQuestionRange? ResolveNetwork(string question, AiSkillMetric metric, bool reliability = false)
    {
        var duration = NetworkDuration.Matches(question);
        var sinceStart = NetworkSession.Matches(question);
        if (duration.Count + sinceStart.Count > 1 || reliability && sinceStart.Count > 0 ||
            OtherTime.IsMatch(NetworkSession.Replace(NetworkDuration.Replace(question, " "), " ")))
            return null;
        if (duration.Count + sinceStart.Count == 0) return new AiQuestionRange();
        if (metric != AiSkillMetric.NetworkTotal) return null;
        if (sinceStart.Count == 1) return new(NetworkSeconds: 0);

        var value = duration[0].Groups["minutes"].Value.ToLowerInvariant();
        var minutes = value switch
        {
            "one" => 1, "five" => 5, "ten" => 10, "fifteen" => 15, "twenty" => 20, "thirty" => 30,
            _ => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0
        };
        return minutes >= 1 && minutes <= (reliability ? 60 : 30) ? new(NetworkSeconds: minutes * 60) : null;
    }

    private static bool TryDate(string question, out DateOnly? date, out string relative, out string rest)
    {
        date = null;
        relative = "";
        rest = question;
        var dates = CalendarDate.Matches(question);
        var relatives = RelativeDate.Matches(question);
        if (dates.Count + relatives.Count > 1) return false;
        if (dates.Count == 1)
        {
            if (!DateOnly.TryParseExact(dates[0].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed)) return false;
            date = parsed;
            rest = CalendarDate.Replace(question, " ");
        }
        else if (relatives.Count == 1)
        {
            relative = relatives[0].Value.ToLowerInvariant();
            rest = RelativeDate.Replace(question, " ");
        }
        return true;
    }
}
