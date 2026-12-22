using System.Globalization;
using System.Text.RegularExpressions;

namespace WinMon.Ai;

/// <summary>Resolves supported Ask AI time ranges from the user's question before a skill reads data.</summary>
internal readonly record struct AiQuestionRange(string? HistoryTime = null, DateTimeOffset? CrashStart = null,
    DateTimeOffset? CrashEnd = null, int? NetworkSeconds = null, DateTimeOffset? ProbeStart = null,
    DateTimeOffset? ProbeEnd = null, DateTimeOffset? SlowdownTime = null, int? HistoryMinutes = null,
    DateTimeOffset? HistoryStart = null, DateTimeOffset? HistoryEnd = null, DateOnly? UsageDate = null,
    AiSavedIncidentQuery? SavedIncidents = null, int? BackgroundTrafficHours = null)
{
    private const int MinutesPerDay = 24 * 60;
    internal const int MaxHistoryMinutes = 7 * MinutesPerDay;

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex CalendarDate = new(@"(?<!\d)\d{4}-\d{2}-\d{2}(?!\d)", Options);
    private static readonly Regex UsageDateToken = new(@"(?<![\d/])(?:\d{4}-\d{2}-\d{2}|\d{1,2}/\d{1,2}/\d{4})(?![\d/])", Options);
    private static readonly Regex RelativeDate = new(@"\b(today|yesterday)\b", Options);
    // "Est" and "ist" are ordinary words in French and German, so lowercase time zones count only after a clock time.
    private const string WordTimeZone = @"\s*[ei]st\b";
    internal static readonly Regex Clock = new(
        @"(?<![\d:])(?<hour>[01]?[0-9]|2[0-3]):(?<minute>[0-5][0-9])(?:\s*(?<marker>[ap])\.?\s*m\.?(?!\w))?(?![\w:])", Options);
    private static readonly Regex LastDay = new(@"\b(?:last|past|previous)\s+(?:24\s*hours?|(?:one|1)\s+day|day)\b", Options);
    private static readonly Regex LastHalfDay = new(@"\b(?:last|past|previous)\s+(?:12|twelve)\s*(?:hours?|hrs?)\b", Options);
    private static readonly Regex LastSevenDays = new(@"\b(?:last|past|previous)\s+(?:7|seven)\s+days\b", Options);
    private static readonly Regex UsageTime = new(
        $@"{LastDay}|(?<halfDay>{LastHalfDay})|(?<yesterday>\b(?:yesterday|(?:last|previous)\s+calendar\s+day)\b)|" +
        $@"(?<today>\btoday\b)|(?<week>\bthis week\b)|(?<sevenDays>{LastSevenDays})|" +
        @"(?<thirtyDays>\b(?:last|past|previous)\s+(?:30|thirty)\s+days\b)|" +
        @"(?<session>\b(?:this session|since\s+(?:(?:the\s+)?(?:start|session start)|(?:WinMon|monitoring)\s+started))\b)",
        Options);
    private static readonly Regex MinuteDuration = new(
        @"\b(?:last|past|previous)\s+(?<minutes>[0-9]+|one|five|ten|fifteen|twenty|thirty)\s+min(?:ute)?s?\b", Options);
    private static readonly Regex HistoryHour = new(@"\b(?:last|past|previous)\s+(?:(?<hours>\d+|one|two|three|four|five|six)\s+)?hours?\b", Options);
    private static readonly Regex HistoryDay = new($@"{LastDay}|\b(?:last|past|previous)\s+24\s*hrs?\b", Options);
    private static readonly Regex HistorySeveralDays = new(
        @"\b(?:last|past|previous)\s+(?<days>[2-6]|two|three|four|five|six)\s+days\b", Options);
    private static readonly Regex LastCalendarWeek = new(@"\b(?:last|previous)\s+(?:calendar\s+)?week\b", Options);
    private static readonly Regex RangeReply = new(
        $@"^\s*(?:(?:and|how about|what about|now|show(?: me)?|check)\s+)?(?:for\s+|over\s+)?(?:the\s+)?" +
        $@"(?<range>{MinuteDuration}|{HistoryHour}|{HistoryDay}|{LastHalfDay}|{HistorySeveralDays}|{LastCalendarWeek}|{LastSevenDays}|{RelativeDate})" +
        @"(?:\s+usage)?\s*[?.!]?\s*$", Options);
    private static readonly Regex NetworkSession = new(@"\bsince\s+(?:(?:the\s+)?(?:start|session start)|(?:WinMon|monitoring) started)\b", Options);
    private const string WindowClock = @"(?:[01]?[0-9]|2[0-3]):[0-5][0-9]";
    private static readonly Regex ClockWindow = new(
        $@"(?<![\d:])(?:(?:from\s+)?(?<start>{WindowClock})(?:\s+to\s+|\s*[–—-]\s*)|" +
        $@"between\s+(?<start>{WindowClock})\s+and\s+)(?<end>{WindowClock})(?![\w:+-]|{WordTimeZone})",
        Options);
    private static readonly Regex WhileClosed = new(
        @"\b(?:while\s+(?:WinMon|the app|it)\s+(?:was\s+)?(?:closed|not running|off)|in the background|background collection)\b", Options);
    private static readonly Regex Overnight = new(@"\b(?:overnight|last night)\b", Options);
    private static readonly Regex EventRelativePeriod = new(@"\b(?:during|while|when)\b", Options);
    private static readonly Regex OtherTime = new(
        @"\b(?:today|yesterday|tomorrow|tonight|(?:last|past|previous|next|this)\s+(?:\d+|\w+\s+(?:seconds?|minutes?|hours?|days?|weeks?|months?|years?)|seconds?|minutes?|hours?|days?|weeks?|months?|years?|morning|afternoon|evening|night)|" +
        @"(?:mon(?:day)?|tue(?:s(?:day)?)?|wed(?:nesday)?|thu(?:rs(?:day)?)?|fri(?:day)?|sat(?:urday)?|sun(?:day)?)|" +
        @"(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)(?:uary|ruary|ch|il|e|y|ust|tember|ober|ember)?|" +
        @"morning|afternoon|evening|night|noon|midnight|ago|since|until|before|after|between|from\s+(?=\d)|UTC|GMT|EDT|[CMP][SD]T|CET|CEST|(?-i:[EI]ST))\b|" +
        @"\d{1,4}[-/]\d{1,2}(?:[-/]\d{1,4})?|\d{1,2}:\d{2}|\b\d+\s*(?:seconds?|minutes?|hours?|days?|weeks?|months?|years?)\b|\b\d{1,2}\s*(?:a|p)\.?\s*m\.?(?!\w)|(?<=[\dT])(?:Z\b|[+-]\d{2}:?\d{2}\b)", Options);

    internal static bool MentionsTime(string question) => OtherTime.IsMatch(question);
    internal static bool MentionsClockWindow(string question) => ClockWindow.IsMatch(question);
    internal static string? HistoryRangeReply(string question) =>
        RangeReply.Match(question) is { Success: true } match ? match.Groups["range"].Value : null;

    internal static int? RollingHistoryMinutes(string question)
    {
        if (!TryDate(question, out var date, out var relative, out var rest) || date is not null || relative == "yesterday")
            return null;
        var minutes = MinuteDuration.Matches(rest);
        var hours = HistoryHour.Matches(rest);
        var days = hours.Count == 0 ? HistoryDay.Matches(rest) : HistoryDay.Matches(HistoryHour.Replace(rest, " "));
        var severalDays = HistorySeveralDays.Matches(rest);
        var remainder = HistoryDay.Replace(HistoryHour.Replace(MinuteDuration.Replace(rest, " "), " "), " ");
        if (minutes.Count + hours.Count + days.Count + severalDays.Count != 1 ||
            OtherTime.IsMatch(HistorySeveralDays.Replace(remainder, " ")))
            return null;
        if (hours.Count == 1)
        {
            var hour = hours[0].Groups["hours"].Value;
            var hourCount = hour.ToLowerInvariant() switch
            {
                "" or "one" => 1, "two" => 2, "three" => 3, "four" => 4, "five" => 5, "six" => 6,
                _ => int.TryParse(hour, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0
            };
            return hourCount is >= 1 and <= MaxHistoryMinutes / 60 ? hourCount * 60 : null;
        }
        if (days.Count == 1) return MinutesPerDay;
        if (severalDays.Count == 1)
            return (severalDays[0].Groups["days"].Value.ToLowerInvariant() switch
            {
                "two" => 2, "three" => 3, "four" => 4, "five" => 5, "six" => 6,
                var number => int.Parse(number, CultureInfo.InvariantCulture)
            }) * MinutesPerDay;
        var count = ReadMinutes(minutes[0]);
        return count is >= 1 and <= MaxHistoryMinutes ? count : null;
    }

    internal static AiUsagePeriod? UsagePeriod(string question)
    {
        if (RequestedUsageDate(question) is not null) return AiUsagePeriod.CalendarDate;
        var periods = UsageTime.Matches(question);
        if (periods.Count > 1 || OtherTime.IsMatch(UsageTime.Replace(question, " "))) return null;
        if (periods.Count == 0 || periods[0].Groups["session"].Success) return AiUsagePeriod.Session;
        var period = periods[0];
        if (period.Groups["yesterday"].Success) return AiUsagePeriod.Yesterday;
        if (period.Groups["today"].Success) return AiUsagePeriod.Today;
        if (period.Groups["week"].Success) return AiUsagePeriod.ThisWeek;
        if (period.Groups["halfDay"].Success) return AiUsagePeriod.Last12Hours;
        if (period.Groups["thirtyDays"].Success) return AiUsagePeriod.LastThirtyDays;
        return period.Groups["sevenDays"].Success ? AiUsagePeriod.LastSevenDays : AiUsagePeriod.Last24Hours;
    }

    internal static int? RollingUsageMinutes(AiUsagePeriod period) => period switch
    {
        AiUsagePeriod.Last12Hours => 12 * 60,
        AiUsagePeriod.Last24Hours => 24 * 60,
        _ => null
    };

    internal static DateOnly? RequestedUsageDate(string question)
    {
        var matches = UsageDateToken.Matches(question);
        if (matches.Count != 1 || OtherTime.IsMatch(UsageDateToken.Replace(question, " "))) return null;
        var value = matches[0].Value;
        var pattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;
        string[] formats = pattern.IndexOf('d') < pattern.IndexOf('M')
            ? ["yyyy-MM-dd", "d/M/yyyy", "M/d/yyyy"] : ["yyyy-MM-dd", "M/d/yyyy", "d/M/yyyy"];
        return DateOnly.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day : null;
    }

    /// <summary>Returns null when the requested range needs clarification.</summary>
    internal static AiQuestionRange? Resolve(AiSkillRequest request, string prompt, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (request.Sources.HasFlag(AiDataSources.AppUsage))
            return ResolveUsageRequest(request, prompt);
        return request.Sources switch
        {
            AiDataSources.DetailedHistory when request.Start is { } start && request.End is { } end =>
                ResolveDetailedRange(start, end, now, zone),
            AiDataSources.DetailedHistory => null,
            AiDataSources.SystemHealth or AiDataSources.DiskCapacity or AiDataSources.MemoryPressure
                or AiDataSources.GpuMemory => ResolveCurrentRequest(request, prompt),
            AiDataSources.ServiceUsage when request.Application is not null => ResolveNamedService(prompt),
            AiDataSources.SavedIncidents => AiSavedIncidents.Resolve(prompt, now, zone),
            AiDataSources.History or AiDataSources.ProcessHistory or AiDataSources.AppCrashes or AiDataSources.SystemEvents
                or AiDataSources.NetworkTraffic
                or AiDataSources.NetworkReliability or AiDataSources.Slowdown => ResolveTimedRequest(request, prompt, now, zone),
            _ => new AiQuestionRange()
        };
    }

    /// <summary>
    /// Resolves a read whose period can come from the model: any read by a cloud model, which understands other languages,
    /// or a local model's follow-up to earlier results.
    /// </summary>
    internal static AiQuestionRange? ResolveModelRequest(AiSkillRequest request, string prompt, DateTimeOffset now, TimeZoneInfo zone) =>
        request switch
        {
            { Sources: AiDataSources.DetailedHistory, Start: { } start, End: { } end } =>
                ResolveDetailedRange(start, end, now, zone),
            // Without an English period to fall back on, the parser would silently substitute a skill's default period.
            { Start: { } start, End: { } end } => ResolveExplicitRange(request, start, end, now, zone) ??
                (MentionsTime(prompt) ? Resolve(request with
                    { Start = null, End = null, HistoryInterval = request.Sources == AiDataSources.History }, prompt, now, zone) : null),
            { Sources: AiDataSources.History, HistoryMinutes: { } minutes } => Resolve(request, prompt, now, zone) ??
                Resolve(request with { HistoryMinutes = null, HistoryInterval = true }, prompt, now, zone) ?? new(HistoryMinutes: minutes),
            { Sources: AiDataSources.History, HistoryTime: { } time } when
                AiHistorySkill.TryResolveCenter(time, now, zone, out var center) && center <= now => new(HistoryTime: time),
            { Sources: AiDataSources.ProcessHistory } => ResolveProcessWindow(prompt, now, zone) ??
                                                         ResolveExtendedHistoryWindow(prompt, now, zone),
            _ => Resolve(request, prompt, now, zone)
        };

    private static AiQuestionRange? ResolveDetailedRange(string start, string end, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!TryDetailedTime(start, now, zone, out var first) || !TryDetailedTime(end, now, zone, out var last) ||
            first >= last || last - first > TimeSpan.FromHours(1) || last > now.AddMinutes(1)) return null;
        return new AiQuestionRange(HistoryStart: first.ToUniversalTime(), HistoryEnd: last.ToUniversalTime());
    }

    private static bool TryDetailedTime(string text, DateTimeOffset now, TimeZoneInfo zone, out DateTimeOffset value)
    {
        if (Regex.IsMatch(text, @"(?:Z|[+-]\d{2}:?\d{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
            DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out value)) return true;
        return AiHistorySkill.TryResolveCenter(text, now, zone, out value);
    }

    private static AiQuestionRange? ResolveExplicitRange(AiSkillRequest request, string start, string end,
        DateTimeOffset now, TimeZoneInfo zone)
    {
        var oldest = now.AddMinutes(-MaxHistoryMinutes);
        // "The last seven days" can start at midnight, up to a day before the oldest readings.
        if (!AiHistorySkill.TryResolveCenter(start, now, zone, out var first) ||
            !AiHistorySkill.TryResolveCenter(end, now, zone, out var last) ||
            first >= last || first >= now || last <= oldest || first < oldest.AddDays(-1)) return null;
        if (first < oldest) first = oldest;
        if (last > now) last = now;
        return request.Sources switch
        {
            AiDataSources.History or AiDataSources.ProcessHistory => new(HistoryStart: first, HistoryEnd: last),
            AiDataSources.Slowdown when last - first <= TimeSpan.FromDays(1) => new(HistoryStart: first, HistoryEnd: last),
            AiDataSources.AppCrashes or AiDataSources.SystemEvents =>
                new(CrashStart: first.ToUniversalTime(), CrashEnd: last.ToUniversalTime()),
            AiDataSources.NetworkReliability => new(ProbeStart: first, ProbeEnd: last),
            // App traffic is totalled over a rolling window that ends now.
            AiDataSources.NetworkTraffic when request.Metric == AiSkillMetric.NetworkTotal && now - last <= TimeSpan.FromMinutes(2) =>
                ResolveNetworkMinutes((int)(now - first).TotalMinutes, reliability: false),
            _ => null
        };
    }

    private static AiQuestionRange? ResolveUsageRequest(AiSkillRequest request, string prompt)
    {
        var usageClauses = AiDataIntent.Split(prompt).Select(part => (Text: part, Request: AiDataIntent.Identify(part)))
            .Where(part => part.Request.Sources.HasFlag(AiDataSources.AppUsage)).ToArray();
        var matching = usageClauses.Where(part => part.Request.Period == request.Period &&
            part.Request.Metric == request.Metric && part.Request.UsageDate == request.UsageDate &&
            string.Equals(part.Request.Application, request.Application, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matching.Length == 1) usageClauses = matching;
        if (usageClauses.Length > 1) return null;
        var usageQuestion = usageClauses.Length == 1 ? usageClauses[0].Text : prompt;
        var period = UsagePeriod(usageQuestion);
        if (period == AiUsagePeriod.CalendarDate)
        {
            var date = RequestedUsageDate(usageQuestion);
            return date == request.UsageDate || request.Period == AiUsagePeriod.Session && request.UsageDate is null
                ? new(UsageDate: date) : null;
        }
        return period == request.Period ||
               usageClauses.Length == 0 && period == AiUsagePeriod.Session && !UsageTime.IsMatch(usageQuestion)
            ? new AiQuestionRange()
            : null;
    }

    private static AiQuestionRange? ResolveCurrentRequest(AiSkillRequest request, string prompt) =>
        AiDataIntent.Split(prompt).Any(part => AiDataIntent.Identify(part).Sources == request.Sources) ||
        !MentionsTime(prompt) ? new AiQuestionRange() : null;

    private static AiQuestionRange? ResolveNamedService(string prompt)
    {
        var clauses = AiDataIntent.Split(prompt).Where(part =>
            AiDataIntent.Identify(part) is { Sources: AiDataSources.ServiceUsage, Application: not null }).ToArray();
        return !MentionsTime(clauses.Length == 1 ? clauses[0] : prompt) ? new AiQuestionRange() : null;
    }

    private static AiQuestionRange? ResolveTimedRequest(AiSkillRequest request, string prompt,
        DateTimeOffset now, TimeZoneInfo zone)
    {
        // Prefer the clause that independently named this skill. For model-only routing, use the whole question.
        var matches = AiDataIntent.Split(prompt).SelectMany(part =>
                AiDataIntent.IdentifyClause(part).Select(selection => (Text: part, Request: selection)))
            .Where(part => part.Request.Sources == request.Sources).ToArray();
        var exact = matches.Where(part => part.Request == request).ToArray();
        if (exact.Length == 1) matches = exact;
        var matchedClauses = matches.Select(match => match.Text).Distinct().ToArray();
        if (matchedClauses.Length > 1) return null;
        var question = matchedClauses.Length == 1 ? matchedClauses[0] : prompt;
        return request.Sources switch
        {
            AiDataSources.History => ResolveRequestedHistory(request, question, now, zone),
            AiDataSources.ProcessHistory => ResolveProcessHistory(request, question, now, zone),
            AiDataSources.AppCrashes or AiDataSources.SystemEvents => ResolveCrashes(question, now, zone),
            AiDataSources.NetworkReliability => ResolveReliability(question, now, zone),
            AiDataSources.Slowdown => ResolveSlowdown(question, now, zone),
            _ => ResolveNetwork(question, request.Metric)
        };
    }

    private static AiQuestionRange? ResolveRequestedHistory(AiSkillRequest request, string question,
        DateTimeOffset now, TimeZoneInfo zone)
    {
        if (request.Period == AiUsagePeriod.Last24Hours)
            return UsagePeriod(question) == AiUsagePeriod.Last24Hours ? new AiQuestionRange() : null;
        if (MentionsClockWindow(question))
            return !request.HistoryInterval && (request.HistoryMinutes is not null || request.HistoryTime is not null)
                ? null : ResolveClockWindow(question, now, zone);
        if (request.HistoryTime is null && RollingHistoryMinutes(question) is { } minutes)
            return request.HistoryMinutes is null || request.HistoryMinutes == minutes ? new(HistoryMinutes: minutes) : null;
        if (request.HistoryMinutes is { } requested)
            return requested == MaxHistoryMinutes && LastSevenDays.IsMatch(question)
                ? ResolveExtendedHistoryWindow(question, now, zone) : null;
        return (request.HistoryInterval ? null : ResolveHistory(question)) ?? (request.IsResourceHistory
            ? ResolveExtendedHistoryWindow(question, now, zone) : null);
    }

    private static AiQuestionRange? ResolveExtendedHistoryWindow(string question, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!TryDate(question, out var date, out var relative, out var rest) || date is not null) return null;
        var week = LastCalendarWeek.Matches(rest);
        var sevenDays = LastSevenDays.Matches(rest);
        if (week.Count + sevenDays.Count + (relative.Length > 0 ? 1 : 0) != 1 ||
            OtherTime.IsMatch(LastSevenDays.Replace(LastCalendarWeek.Replace(rest, " "), " ")))
            return null;

        if (sevenDays.Count == 1) return new(HistoryStart: now.AddDays(-7), HistoryEnd: now);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var first = today;
        DateOnly? end = null;
        if (week.Count == 1)
        {
            var firstDayOfWeek = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
            var daysIntoWeek = (7 + (int)today.DayOfWeek - (int)firstDayOfWeek) % 7;
            end = today.AddDays(-daysIntoWeek);
            first = end.Value.AddDays(-7);
        }
        else if (relative == "yesterday")
        {
            first = today.AddDays(-1);
            end = today;
        }

        var start = LocalMidnight(first, zone);
        var finish = end is { } last ? LocalMidnight(last, zone) : now;
        return start is not null && finish > start ? new(HistoryStart: start, HistoryEnd: finish) : null;
    }

    private static AiQuestionRange? ResolveProcessHistory(AiSkillRequest request, string question,
        DateTimeOffset now, TimeZoneInfo zone)
    {
        var target = AiProcessHistory.Identify(question);
        if (target.Sources != AiDataSources.ProcessHistory || target.ProcessId != request.ProcessId ||
            !string.Equals(target.Application, request.Application, StringComparison.OrdinalIgnoreCase)) return null;
        return ResolveProcessWindow(question, now, zone);
    }

    private static AiQuestionRange? ResolveProcessWindow(string question, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (MentionsClockWindow(question)) return ResolveClockWindow(question, now, zone);
        return RollingHistoryMinutes(question) is { } minutes and <= MinutesPerDay
            ? new(HistoryStart: now.AddMinutes(-minutes), HistoryEnd: now) : null;
    }

    /// <summary>The time of a <see cref="Clock"/> match as HH:mm, or null when its hour does not fit its a.m. or p.m. marker.</summary>
    internal static string? ClockText(Match clock)
    {
        var hour = int.Parse(clock.Groups["hour"].Value, CultureInfo.InvariantCulture);
        var marker = clock.Groups["marker"].Value;
        if (marker.Length > 0)
        {
            if (hour is < 1 or > 12) return null;
            hour = hour % 12 + (marker.Equals("p", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        }

        return FormattableString.Invariant($"{hour:00}:{clock.Groups["minute"].Value}");
    }

    internal static AiQuestionRange? ResolveHistory(string question)
    {
        var clocks = Clock.Matches(question);
        if (clocks.Count != 1) return null;
        var clock = clocks[0];
        if (ClockText(clock) is not { } clockText) return null;
        var withoutClock = question.Remove(clock.Index, clock.Length).Insert(clock.Index, " ");
        if (!TryDate(withoutClock, out var date, out var relative, out var rest) ||
            OtherTime.IsMatch(rest) || Regex.IsMatch(question[(clock.Index + clock.Length)..], @"^\s*(?:Z\b|[+-]\d{2}:?\d{2}\b)|^" + WordTimeZone, Options))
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
        return ResolveCrashCalendarDay(date, relative, now, zone);
    }

    private static AiQuestionRange? ResolveCrashCalendarDay(DateOnly? date, string relative, DateTimeOffset now,
        TimeZoneInfo zone)
    {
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
        if (MentionsClockWindow(question)) return ResolveClockWindow(question, now, zone);
        if (RollingHistoryMinutes(question) is { } minutes and <= MinutesPerDay)
            return new(HistoryStart: now.AddMinutes(-minutes), HistoryEnd: now);
        if (!OtherTime.IsMatch(question)) return new AiQuestionRange();
        if (ResolveHistory(question)?.HistoryTime is not { } time ||
            !AiHistorySkill.TryResolveCenter(time, now, zone, out var center)) return null;
        return center <= now ? new(SlowdownTime: center) : null;
    }

    private static AiQuestionRange? ResolveReliability(string question, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!TryDate(question, out var date, out var relative, out var rest)) return null;
        var windows = ClockWindow.Matches(rest);
        if (windows.Count == 0 && date is null && relative.Length == 0)
        {
            var rolling = ResolveNetwork(question, AiSkillMetric.NetworkTotal, reliability: true);
            return rolling?.NetworkSeconds is null && EventRelativePeriod.IsMatch(question) ? null : rolling;
        }
        var window = ResolveClockWindow(question, now, zone);
        return window is { } range ? new(ProbeStart: range.HistoryStart, ProbeEnd: range.HistoryEnd) : null;
    }

    private static AiQuestionRange? ResolveClockWindow(string question, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!TryDate(question, out var date, out var relative, out var rest)) return null;
        var windows = ClockWindow.Matches(rest);
        if (windows.Count != 1 || OtherTime.IsMatch(ClockWindow.Replace(rest, " "))) return null;
        var window = windows[0];
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var day = date ?? (relative == "yesterday" ? today.AddDays(-1) : today);
        var start = FormattableString.Invariant($"{day:yyyy-MM-dd}T{window.Groups["start"].Value.PadLeft(5, '0')}");
        var end = FormattableString.Invariant($"{day:yyyy-MM-dd}T{window.Groups["end"].Value.PadLeft(5, '0')}");
        return AiHistorySkill.TryResolveCenter(start, now, zone, out var first) &&
               AiHistorySkill.TryResolveCenter(end, now, zone, out var last) &&
               last > first && last <= now
            ? new(HistoryStart: first, HistoryEnd: last)
            : null;
    }

    private static AiQuestionRange? ResolveNetwork(string question, AiSkillMetric metric, bool reliability = false)
    {
        if (!reliability)
        {
            // Past hours come from background collection, which keeps hourly totals for seven days.
            var rolling = RollingHistoryMinutes(question);
            if (rolling is >= 60) return new(BackgroundTrafficHours: Math.Min(168, (rolling.Value + 59) / 60));
            if (Overnight.IsMatch(question)) return new(BackgroundTrafficHours: 12);
            if (WhileClosed.IsMatch(question) && !OtherTime.IsMatch(question)) return new(BackgroundTrafficHours: 24);
        }

        var duration = MinuteDuration.Matches(question);
        var sinceStart = NetworkSession.Matches(question);
        if (duration.Count + sinceStart.Count > 1 || reliability && sinceStart.Count > 0 ||
            OtherTime.IsMatch(NetworkSession.Replace(MinuteDuration.Replace(question, " "), " ")))
            return null;
        if (duration.Count == 0 && sinceStart.Count == 0) return new AiQuestionRange();
        if (metric != AiSkillMetric.NetworkTotal) return null;
        if (sinceStart.Count == 1) return new(NetworkSeconds: 0);

        var minutes = ReadMinutes(duration[0]);
        return ResolveNetworkMinutes(minutes, reliability);
    }

    private static AiQuestionRange? ResolveNetworkMinutes(int minutes, bool reliability) =>
        minutes >= 1 && minutes <= (reliability ? 60 : 30) ? new(NetworkSeconds: minutes * 60) : null;

    private static int ReadMinutes(Match duration) =>
        duration.Groups["minutes"].Value.ToLowerInvariant() switch
        {
            "one" => 1, "five" => 5, "ten" => 10, "fifteen" => 15, "twenty" => 20, "thirty" => 30,
            var value => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0
        };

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
