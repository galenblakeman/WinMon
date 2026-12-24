using System.Globalization;
using System.Text.RegularExpressions;

namespace WinMon.Ai;

internal static partial class AiDataIntent
{
    internal static bool IsExplicitCurrentSystemRequest(string question) =>
        CurrentTime().IsMatch(question) && ResourceQuestion().IsMatch(question) &&
        !Regex.IsMatch(question, @"\b(?:app(?:lication)?s?|process(?:es)?|programs?)\b", RegexOptions.IgnoreCase) &&
        !ExplicitHistoricalScope().IsMatch(question);

    [GeneratedRegex(@"\b(?:histor(?:y|ical)|peak|spike|previous|earlier|ago|yesterday|last\s+\d+|at\s+that\s+time)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitHistoricalScope();

    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string QuestionConjunction = @"(?:,\s*|\s+)(?:and(?:\s+also)?|alongside|along with|including|plus|with|as well as)\s+";
    private const string Processor = @"(?:cpu|processor|gpu|graphics card)";
    private const string GpuDetailTopic = @"(?:gpu|graphics card)(?:['’]s)?\s+(?:fan(?: speed| rpm)?|" +
        @"(?:graphics )?clock(?: speed| frequency)?|temp(?:erature)? limits?|" +
        @"(?:warning(?: and (?:maximum|max))?|maximum|max)\s+temp(?:erature)?s?)";
    private const string DiskLatencyTopic = @"(?:disk|drive)\s+(?:latency|response time)";
    private const string RankedResource = @"(?:cpu|processor|memory|ram|disk|gpu|network|internet|wi-?fi|bandwidth)";
    private const string RecordedTopic = @"(?:(?:primary|secondary|second)\s+)?" + DiskLatencyTopic + "|" +
        Processor + @"\s+temp(?:erature)?";
    private const string NetworkNamedItem = "drive|share|folder|printer|location|explorer";
    private const string OtherSharedTopic = @"hardware\s+(?:info(?:rmation)?|specs)|system health|network reliability|" + GpuDetailTopic;

    internal static string[] Split(string question) => FollowUpQuestion().Split(question)
        .SelectMany(SplitRecordedTopics)
        .Select((part, index) => index > 0 && SharedVerbTopic().IsMatch(part) ? "show " + part : part).ToArray();

    private static string[] SplitRecordedTopics(string part)
    {
        if ((CombinedTemperatures().IsMatch(part) || CombinedDiskLatencies().IsMatch(part)) &&
            AiChartReply.ExplicitRequest().IsMatch(part)) return [part];
        var topics = RecordedTopicBoundary().Split(part);
        return topics.Length > 1 && IsPeakQuestion(topics[0]) &&
               topics.Skip(1).All(topic => !CurrentTime().IsMatch(topic)) &&
               AiQuestionRange.RollingHistoryMinutes(part) is not null
            ? [part] : topics;
    }

    internal static AiSkillRequest[] IdentifyRequests(string question, AiMessage[]? prior = null)
    {
        var parts = Split(question);
        if (IdentifyOverview(parts) is { } overview) return overview;
        if (parts.Length > AiDataTool.MaxCalls) return [];
        var requests = parts.SelectMany(IdentifyClause).ToArray();
        if (requests.Length > AiDataTool.MaxCalls || requests.Any(request => request.Sources == AiDataSources.None))
            return [];
        return ApplyPreviousPeakMetric(question, requests, prior);
    }

    /// <summary>
    /// Removes a trailing request for answer metadata when the preceding question already identifies every reading.
    /// The full prompt still goes to the model; this text is used only to choose the local data reads.
    /// </summary>
    internal static string DirectRoutingQuestion(string question)
    {
        var questionEnd = question.IndexOf('?');
        if (questionEnd < 0 || questionEnd == question.Length - 1) return question;
        var detailRequest = question[(questionEnd + 1)..];
        return AnswerMetadataRequest().IsMatch(detailRequest) ? question[..(questionEnd + 1)] : question;
    }

    private const string AnswerMetadata = @"(?:(?:the\s+)?(?:resolved\s+)?time\s+range|recorded\s+coverage|coverage|missing\s+time|peak\s+times?|units?|whether\s+apps?\s+that\s+have\s+exited\s+are\s+included)";

    [GeneratedRegex(@"^\s*(?:use\s+the\s+same\s+time\s+window\s+for\s+all\s+\w+\s+and\s+)?(?:include|report|state|note)\s+" +
        AnswerMetadata + @"(?:(?:\s*,\s*(?:and\s+)?|\s+and\s+)" + AnswerMetadata + @")*\s*[.!]?\s*$", IgnoreCase)]
    private static partial Regex AnswerMetadataRequest();

    /// <summary>
    /// Whether WinMon understands the whole question, so a cloud model has nothing to interpret. Incident searches run on
    /// this computer, and the tool cannot express a service host PID or a named startup entry.
    /// </summary>
    internal static bool IsPlainDataRequest(string question) => Split(question).All(part =>
        PlainDataRequest().IsMatch(part) || AiSavedIncidents.Matches(part) || AiDiskCapacity.Matches(part) ||
        SamplePerformanceQuestion().IsMatch(part) || RecorderStatusQuestion().IsMatch(part) || ProcessCountRanking().IsMatch(part) ||
        Identify(part) is { ServiceHostPid: not null } or { Sources: AiDataSources.StartupApps, Application: not null });

    // Every word must be one that the router reads as a resource, period, ranking or app subject.
    [GeneratedRegex(@"^\s*(?:please\s+)?(?:show(?:\s+me)?|list|plot|graph|chart|which|what(?:['’]s|\s+is)\s+using|" +
        @"what(?=\s+(?:apps?|programs?|processes)\b)|how\s+busy\s+is)(?:[\s,:/-]+(?:" +
        @"my|the|me|a|an|and|or|of|for|by|over|in|on|at|from|to|between|during|since|with|as|is|are|have|has|been|this|top|most|busiest|" +
        @"live|current(?:ly)?|latest|recent|right|now|today|yesterday|last|past|previous|\d+|one|two|three|four|five|six|seven|ten|fifteen|twenty|thirty|" +
        @"seconds?|minutes?|mins?|hours?|days?|week|session|start|started|winmon|monitoring|" +
        @"pc|computer|machine|apps?|applications?|programs?|process(?:es)?|windows\s+services?|services?|[\w.-]+\.exe|" +
        @"cpu|processor|gpu|graphics\s+card|memory|ram|vram|disk|drive|i|o|network|internet|wi|fi|wifi|bandwidth|primary|secondary|private|" +
        @"use|uses|used|using|usage|utili[sz]ation|activity|traffic|data|time|peaks?|average|readings?|performance|history|" +
        @"temp(?:erature)?s?|latency|response|commit(?:ted)?|paging|reads|pressure|reliability|fan|clock|speed|limits?|" +
        @"sent|received|sending|receiving|uploads?|downloads?|uploading|downloading|line|bar|charts?|graphs?|plots?|" +
        @"hardware|info(?:rmation)?|specs|system|health|startup|crash(?:ed|es|ing)?|hangs?" +
        @")(?!\w))+\s*[?.!]*\s*$", IgnoreCase)]
    private static partial Regex PlainDataRequest();

    internal static IEnumerable<AiSkillRequest> IdentifyClause(string question)
    {
        var request = Identify(question);
        if (request.Sources == AiDataSources.History && AiChartReply.ExplicitRequest().IsMatch(question))
        {
            if (CombinedTemperatures().IsMatch(question))
                return [request with { Metric = AiSkillMetric.CpuTemperature }, request with { Metric = AiSkillMetric.GpuTemperature }];
            if (CombinedDiskLatencies().IsMatch(question))
                return [request with { Metric = AiSkillMetric.DiskLatency }, request with { Metric = AiSkillMetric.SecondaryDiskLatency }];
        }
        if (request is { Sources: AiDataSources.NetworkTraffic, Application: null } &&
            ResourceList().Match(question).Value is { } resources && HistoryMetricName().IsMatch(resources))
            // Live rankings cover every named resource. The model chooses the skills for a recorded period.
            return request.Metric == AiSkillMetric.NetworkRate && !AiQuestionRange.MentionsTime(question)
                ? PeakMetrics(resources).Select(LiveMetric).Distinct()
                    .Select(metric => new AiSkillRequest(AiDataSources.LivePerformance, metric)).Prepend(request)
                : [default];
        if (request is { Sources: AiDataSources.LivePerformance or AiDataSources.AppUsage, Application: null } &&
            ResourceList().Match(question) is { Success: true } ranked && HistoryMetricName().IsMatch(ranked.Value))
            return PeakMetrics(ranked.Value).Select(LiveMetric).Distinct().Select(metric => request with { Metric = metric });
        return request is { Sources: AiDataSources.History } && (request.HistoryMinutes is not null || request.HistoryInterval)
            ? PeakMetrics(question, request.HistoryInterval).Select(metric => request with { Metric = metric })
            : [request];
    }

    // Live readings and app rankings have no per-disk metric, so the second disk ranks process I/O.
    private static AiSkillMetric LiveMetric(AiSkillMetric metric) => metric == AiSkillMetric.SecondaryIo ? AiSkillMetric.Io : metric;

    private static AiSkillRequest[]? IdentifyOverview(string[] parts)
    {
        if (!IsPerformanceOverview(parts)) return null;
        return AiQuestionRange.UsagePeriod(parts[0]) switch
        {
            AiUsagePeriod.Last24Hours => [new(AiDataSources.History, Period: AiUsagePeriod.Last24Hours),
                new(AiDataSources.AppUsage, Period: AiUsagePeriod.Last24Hours), new(AiDataSources.AppCrashes)],
            AiUsagePeriod.Session => [new(AiDataSources.LivePerformance), new(AiDataSources.SystemHealth)],
            _ => null
        };
    }

    private static AiSkillRequest[] ApplyPreviousPeakMetric(string question, AiSkillRequest[] requests, AiMessage[]? prior)
    {
        if (requests is [{ Sources: AiDataSources.History, HistoryMinutes: not null } rolling] &&
            RollingHistoryPrompt().IsMatch(question) &&
            prior is [.., { Role: "user", Content: var earlierText }, { Role: "assistant" }] &&
            AiLocalizedPrompts.ForRouting(earlierText) is { } earlier && IsPeakQuestion(earlier))
            return PeakMetrics(earlier).Take(AiDataTool.MaxCalls).Select(metric => rolling with { Metric = metric }).ToArray();
        return requests.Distinct().ToArray();
    }

    internal static bool IsPerformanceOverview(string question) => IsPerformanceOverview(Split(question));

    private static bool IsPerformanceOverview(string[] parts)
    {
        return PerformanceOverview().IsMatch(parts[0]) &&
               (parts.Length == 1 || parts.Length == 2 && PerformanceAdvice().IsMatch(parts[1]));
    }

    internal static string? PerformanceDayFollowUp(string prompt, AiMessage[] prior) =>
        PerformanceDayReply().IsMatch(prompt) &&
        prior is [.., { Role: "user", Content: var question }, { Role: "assistant" }] &&
        IsPerformanceOverview(question) && AiQuestionRange.UsagePeriod(Split(question)[0]) == AiUsagePeriod.Session
            ? "How has my computer been performing over the last 24 hours?"
            : null;

    internal static string? HistoryRangeFollowUp(string prompt, AiMessage[] prior)
    {
        if (AiQuestionRange.HistoryRangeReply(prompt) is not { } range) return null;
        for (var index = prior.Length - 2; index >= 0; index -= 2)
        {
            if (prior[index] is not { Role: "user", Content: var text } || prior[index + 1].Role != "assistant")
                return null;
            var question = AiLocalizedPrompts.ForRouting(text);
            if (AiQuestionRange.HistoryRangeReply(question) is not null) continue;
            var requests = IdentifyRequests(question);
            if (requests is [{ Sources: AiDataSources.AppUsage, Application: null, Metric: var usageMetric }] &&
                AiQuestionRange.UsagePeriod(range) is not null)
            {
                var label = usageMetric switch
                {
                    AiSkillMetric.Io => "disk I/O",
                    AiSkillMetric.Gpu => "GPU time",
                    _ => "CPU time"
                };
                return $"Show top apps by {label} over {range}";
            }
            var metric = requests switch
            {
                [{ Sources: AiDataSources.SystemHealth }] or [{ Sources: AiDataSources.History, HistoryTime: not null }]
                    => HistoryTopic(question),
                [{ IsResourceHistory: true, Metric: var requestedMetric }] => requestedMetric,
                _ => null
            };
            return metric switch
            {
                AiSkillMetric.CpuTemperature => $"CPU temperature {range}",
                AiSkillMetric.GpuTemperature => $"GPU temperature {range}",
                AiSkillMetric.DiskLatency => $"disk latency {range}",
                AiSkillMetric.SecondaryDiskLatency => $"secondary disk latency {range}",
                AiSkillMetric.Cpu => $"CPU usage {range}",
                AiSkillMetric.Gpu => $"GPU utilization {range}",
                AiSkillMetric.Memory => $"RAM usage {range}",
                AiSkillMetric.Commit => $"memory commit {range}",
                AiSkillMetric.Paging => $"paging reads {range}",
                AiSkillMetric.Io => $"primary disk activity {range}",
                AiSkillMetric.SecondaryIo => $"second disk activity {range}",
                _ => null
            };
        }
        return null;
    }

    internal static string? ConfirmedUsageQuestion(string prompt, AiMessage[] prior)
    {
        if (!UsageConfirmation().IsMatch(prompt) || prior is not
            [.., { Role: "user", Content: var text }, { Role: "assistant", WinMonData: null, UsesWinMonContext: false }])
            return null;
        var question = AiLocalizedPrompts.ForRouting(text);
        return ProcessUsageQuestion().IsMatch(question) || IsLiveServiceAdvice(question) ||
               AiPortLookup.Parse(question) is not null || AiDiskCapacity.Matches(question)
            ? question : null;
    }

    private static bool IsLiveServiceAdvice(string question) =>
        ServiceAdviceQuestion().IsMatch(question) && !AiQuestionRange.MentionsTime(question);

    // Route clear questions even when a small local model does not issue a tool call.
    internal static AiSkillRequest Identify(string question)
    {
        if (GeneralQuestion().IsMatch(question)) return default;
        if (RecorderStatusQuestion().IsMatch(question)) return new(AiDataSources.RecorderStatus);
        if (ProcessCountRanking().Match(question) is { Success: true } ranking)
            return new(AiDataSources.LivePerformance, ranking.Groups["metric"].Value.StartsWith("thread",
                StringComparison.OrdinalIgnoreCase) ? AiSkillMetric.Threads : AiSkillMetric.Handles);
        if (SamplePerformanceQuestion().Match(question) is { Success: true } sample &&
            int.TryParse(sample.Groups["seconds"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) &&
            seconds is >= 1 and <= 60)
        {
            if (!sample.Groups["pid"].Success) return new(AiDataSources.SamplePerformance, DurationSeconds: seconds);
            if (int.TryParse(sample.Groups["pid"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 0)
                return new(AiDataSources.SamplePerformance, ProcessId: pid, DurationSeconds: seconds);
        }
        if (AiSavedIncidents.Matches(question)) return new(AiDataSources.SavedIncidents);
        var processHistory = AiProcessHistory.Identify(question);
        if (processHistory.Sources != AiDataSources.None) return processHistory;
        var specialized = IdentifyCapacityOrServices(question);
        if (specialized.Sources != AiDataSources.None) return specialized;
        var recorded = IdentifyCrashesOrHistory(question);
        if (recorded.Sources != AiDataSources.None) return recorded;
        if (SlowdownQuestion().IsMatch(question)) return new(AiDataSources.Slowdown);
        if (ReliabilityQuestion().IsMatch(question)) return new(AiDataSources.NetworkReliability);
        if (HardwareQuestion().IsMatch(question)) return new(AiDataSources.HardwareInfo);
        if (HealthQuestion().IsMatch(question))
            return new(AiQuestionRange.MentionsTime(question) ? AiDataSources.History : AiDataSources.SystemHealth);
        if (GpuDetailsQuestion().IsMatch(question) && !AiQuestionRange.MentionsTime(question))
            return new(AiDataSources.SystemHealth);
        return IdentifyUsage(question);
    }

    // Instructions, definitions and buying advice need no readings from this computer.
    [GeneratedRegex(@"^\s*(?:(?:can|could|would)\s+you\s+)?(?:please\s+)?(?:show|tell|teach)\s+me\s+how\s+to\b|" +
        @"^\s*what\s+(?:is|are)\s+an?\b|\b(?:price|costs?|best)\b", IgnoreCase)]
    private static partial Regex GeneralQuestion();

    [GeneratedRegex(@"^\s*(?:(?:show|list)\s+(?:me\s+)?(?:the\s+)?top\s+processes\s+by|which\s+processes\s+have\s+the\s+most)\s+(?<metric>threads?|handles?)(?:\s+(?:right\s+)?now)?[?.!]?\s*$", IgnoreCase)]
    private static partial Regex ProcessCountRanking();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:sample|monitor)\s+(?:system\s+performance|performance|pid\s+(?<pid>[0-9]+))\s+for\s+(?:the\s+next\s+)?(?<seconds>[0-9]+)\s+seconds?\s*[?.!]*\s*$", IgnoreCase)]
    private static partial Regex SamplePerformanceQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:show|check)\s+(?:the\s+)?(?:recorder|background collection)\s+status|is\s+background collection\s+working)\s*[?.!]*\s*$", IgnoreCase)]
    private static partial Regex RecorderStatusQuestion();

    private static AiSkillRequest IdentifyCapacityOrServices(string question)
    {
        if (AppPortsQuestion().Match(question) is { Success: true } ports)
            return new(AiDataSources.AppPorts, Application: ports.Groups["app"].Value.Trim());
        if (SignatureQuestion().Match(question) is { Success: true } signed)
            return new(AiDataSources.ProcessSignature, Application: signed.Groups["app"].Value.Trim());
        if (SystemEventsQuestion().IsMatch(question)) return new(AiDataSources.SystemEvents);
        if (CaptureRulesQuestion().IsMatch(question)) return new(AiDataSources.CaptureRules);
        if (NamedStartupQuestion().Match(question) is { Success: true } startup)
            return new(AiDataSources.StartupApps, Application: startup.Groups["name"].Value.Trim());
        if (StartupQuestion().IsMatch(question)) return new(AiDataSources.StartupApps);
        if (AiDiskCapacity.Matches(question)) return new(AiDataSources.DiskCapacity);
        if (MemoryPressureQuestion().IsMatch(question)) return new(AiDataSources.MemoryPressure);
        if (GpuMemoryQuestion().IsMatch(question)) return new(AiDataSources.GpuMemory);
        if (ServiceHostQuestion().Match(question) is { Success: true } host &&
            int.TryParse(host.Groups["pid"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 0)
            return new(AiDataSources.ServiceUsage, ServiceHostPid: pid);
        var service = NamedServiceQuestion().Match(question);
        if (service.Success)
            return new(AiDataSources.ServiceUsage, UsageMetric(service.Groups["metric"].Value),
                Application: (service.Groups["prefix"].Success ? service.Groups["prefix"] : service.Groups["suffix"]).Value.Trim());
        if (IsLiveServiceAdvice(question)) return new(AiDataSources.ServiceUsage);
        if (ServiceRankingQuestion().IsMatch(question) && !AiQuestionRange.MentionsTime(question))
            return new(AiDataSources.ServiceUsage, Memory().IsMatch(question) ? AiSkillMetric.Memory :
                Io().IsMatch(question) ? AiSkillMetric.Io : AiSkillMetric.Cpu);
        return default;
    }

    [GeneratedRegex(@"^\s*which ports is\s+(?<app>[^?\r\n]{1,120}?)\s+using\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex AppPortsQuestion();

    [GeneratedRegex(@"^\s*is\s+(?<app>[^?\r\n]{1,120}?)\s+digitally signed\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex SignatureQuestion();

    [GeneratedRegex(@"^\s*show windows system log events(?:\s+from the last 24 hours)?\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex SystemEventsQuestion();

    [GeneratedRegex(@"^\s*what capture rules do i have\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex CaptureRulesQuestion();

    [GeneratedRegex(@"^\s*show startup entry for\s+(?<name>[^?\r\n]{1,120}?)\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex NamedStartupQuestion();

    [GeneratedRegex(@"^\s*how busy is the Windows service host with PID\s+(?<pid>[0-9]{1,10})\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex ServiceHostQuestion();

    private static AiSkillRequest IdentifyCrashesOrHistory(string question)
    {
        var namedCrashChart = NamedCrashChart().Match(question);
        if (namedCrashChart.Success)
            return new(AiDataSources.AppCrashes, Application: namedCrashChart.Groups["app"].Value.Trim());
        if (CrashQuestion().IsMatch(question)) return new(AiDataSources.AppCrashes);
        var namedFailure = NamedFailureQuestion().Match(question);
        if (namedFailure.Success)
            return new(AiDataSources.AppCrashes, Application: namedFailure.Groups["app"].Value.Trim());
        var historyTopic = HistoryTopic(question);
        if (AiQuestionRange.MentionsClockWindow(question) &&
            (HistoryQuestion().IsMatch(question) || PerformanceOverview().IsMatch(question) || HistoryMetricName().IsMatch(question)))
            return new(AiDataSources.History, Metric: PeakMetrics(question).First(), HistoryInterval: true);
        if ((RollingHistoryPrompt().IsMatch(question) || IsPeakQuestion(question) ||
             ExplicitHistoryQuestion().IsMatch(question) || HealthQuestion().IsMatch(question) ||
             historyTopic is not null) &&
            AiQuestionRange.RollingHistoryMinutes(question) is { } minutes)
            return new(AiDataSources.History, Metric: PeakMetrics(question).First(), HistoryMinutes: minutes);
        if (historyTopic is { } chartMetric && AiChartReply.ExplicitRequest().IsMatch(question) &&
            AiQuestionRange.ResolveHistory(question) is { HistoryTime: { } chartTime })
            return new(AiDataSources.History, Metric: chartMetric, HistoryTime: chartTime);
        if (TryHistoryQuestion(question) is { } time)
            return new(AiDataSources.History, HistoryTime: time);
        if (historyTopic is { } pointMetric && AiQuestionRange.ResolveHistory(question) is { HistoryTime: { } pointTime })
            return new(AiDataSources.History, pointMetric, HistoryTime: pointTime);
        if (historyTopic is { } metric && AiQuestionRange.MentionsTime(question))
            return new(AiDataSources.History, metric, HistoryInterval: true);
        if (IsPeakQuestion(question) && AiQuestionRange.MentionsTime(question))
            return new(AiDataSources.History, PeakMetrics(question).First(), HistoryInterval: true);
        if (ExplicitHistoryQuestion().IsMatch(question) && AiQuestionRange.MentionsTime(question))
            return new(AiDataSources.History);
        return default;
    }

    [GeneratedRegex(@"\b(?:cpu(?:\s+temp(?:erature)?s?)?\s+and\s+gpu|gpu(?:\s+temp(?:erature)?s?)?\s+and\s+cpu)\s+temp(?:erature)?s?\b", IgnoreCase)]
    private static partial Regex CombinedTemperatures();

    [GeneratedRegex(@"\b(?:primary(?:\s+" + DiskLatencyTopic + @")?\s+and\s+secondary|secondary(?:\s+" +
        DiskLatencyTopic + @")?\s+and\s+primary)\s+" + DiskLatencyTopic + @"\b", IgnoreCase)]
    private static partial Regex CombinedDiskLatencies();

    private static AiSkillMetric? HistoryTopic(string question)
    {
        if (HistoryMetricName().Match(question) is { Success: true } thermal &&
            (thermal.Groups["primaryTemperature"].Success || thermal.Groups["secondaryTemperature"].Success ||
             thermal.Groups["cpuLimited"].Success || thermal.Groups["gpuLimited"].Success))
            return PeakMetrics(question).First();
        var match = DayAndWeekTrendQuestion().Match(question);
        if (GpuDetailsQuestion().IsMatch(question)) return null;
        if (!match.Success)
            return HistoryResourceTopic().IsMatch(question) && !ChartAppUsage().IsMatch(question) &&
                   !NamedUsageLookup().IsMatch(question) ? PeakMetrics(question).First() : null;
        if (match.Groups["latency"].Success)
            return match.Groups["secondary"].Success ? AiSkillMetric.SecondaryDiskLatency : AiSkillMetric.DiskLatency;
        return match.Groups["gpu"].Success ? AiSkillMetric.GpuTemperature : AiSkillMetric.CpuTemperature;
    }

    private static AiSkillRequest IdentifyUsage(string question)
    {
        var traffic = NamedTrafficQuestion().Match(question);
        if (traffic.Success)
        {
            var totals = traffic.Groups["total"].Success || NetworkTotals().IsMatch(question);
            var name = traffic.Groups["past"].Success ? traffic.Groups["past"] : traffic.Groups["live"];
            return new(AiDataSources.NetworkTraffic, totals ? AiSkillMetric.NetworkTotal : AiSkillMetric.NetworkRate,
                Application: name.Value.Trim());
        }
        var trafficLookup = NamedTrafficLookup().Match(question);
        if (trafficLookup.Success)
            return new(AiDataSources.NetworkTraffic,
                NetworkTotals().IsMatch(question) ? AiSkillMetric.NetworkTotal : AiSkillMetric.NetworkRate,
                Application: trafficLookup.Groups["app"].Value.Trim());
        var app = NamedUsageQuestion().Match(question);
        if (!app.Success) app = NamedUsageLookup().Match(question);
        var usageDate = AiQuestionRange.RequestedUsageDate(question);
        if (app.Success)
            return new(AiDataSources.AppUsage, UsageMetric(app.Groups["metric"].Value), Period(question),
                Application: app.Groups["app"].Value.Trim(), UsageDate: usageDate);
        if (AiChartReply.ExplicitRequest().IsMatch(question) && ChartAppUsage().IsMatch(question))
        {
            var chartMetric = UsageMetric(question);
            if (chartMetric != AiSkillMetric.Memory)
                return new(AiDataSources.AppUsage, chartMetric, Period(question), UsageDate: usageDate);
        }
        var processUsage = ProcessUsageQuestion().IsMatch(question);
        var cpuUserRanking = CpuUserRanking().IsMatch(question);
        if (!processUsage && !cpuUserRanking && !DirectQuestion().IsMatch(question)) return default;
        if (NetworkRanking().IsMatch(question))
            return new(AiDataSources.NetworkTraffic,
                NetworkTotals().IsMatch(question) ? AiSkillMetric.NetworkTotal : AiSkillMetric.NetworkRate);
        var metric = UsageMetric(question);
        var period = Period(question);
        if (processUsage)
        {
            if (period != AiUsagePeriod.Session || UsageTotals().IsMatch(question))
                return metric == AiSkillMetric.Memory ? default : new(AiDataSources.AppUsage, metric, period, UsageDate: usageDate);
            return AiQuestionRange.MentionsTime(question) ? default : new(AiDataSources.LivePerformance, metric);
        }
        var request = IdentifyRankedUsage(question, metric, period, cpuUserRanking);
        return request.Sources.HasFlag(AiDataSources.AppUsage) ? request with { UsageDate = usageDate } : request;
    }

    [GeneratedRegex(@"^\s*(?:(?:can|could|would)\s+you\s+)?(?:please\s+)?" +
        @"(?:(?:show(?:\s+me)?|plot|graph|chart|report|check|get|summari[sz]e|compare|how\s+(?:did|has|was|is)|what\s+(?:was|is))\s+)?" +
        @"(?:(?:the|my|system)\s+)*(?:cpu|processor|gpu|graphics card|memory|ram|paging(?:\s+reads?)?|" +
        @"(?:memory\s+)?commit(?:ted)?(?:\s+(?:memory|charge))?|(?:(?:primary|second|secondary)\s+)?disk\s+activity)" +
        @"(?:\s+(?:usage|utili[sz]ation|load|history|rates?|reads per second))?" +
        @"(?=\s*(?:$|[,.?!]|\b(?:and|over|in|for|during|from|between|on|at|today|yesterday|last|past|previous|changed?|vary|trend|perform)\b))", IgnoreCase)]
    private static partial Regex HistoryResourceTopic();

    [GeneratedRegex(@"\b(?:(?:apps?|applications?)\s+usage|(?:top|ranked)\s+(?:\d+\s+)?(?:apps|applications))\b", IgnoreCase)]
    private static partial Regex ChartAppUsage();

    private static AiSkillRequest IdentifyRankedUsage(string question, AiSkillMetric metric, AiUsagePeriod period, bool cpuUserRanking)
    {
        var live = LiveReadings().IsMatch(question) ||
                   CurrentTime().IsMatch(question) && ResourceQuestion().IsMatch(question);
        var ranked = cpuUserRanking || AppRanking().IsMatch(question);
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
        var match = AiQuestionRange.Clock.Match(question);
        if (!match.Success || AiQuestionRange.ClockText(match) is not { } time) return null;
        var date = HistoryDate().Match(question);
        if (date.Success) return $"{date.Value}T{time}";
        return Yesterday().IsMatch(question) ? $"yesterday {time}" : time;
    }

    private static AiUsagePeriod Period(string question) =>
        AiQuestionRange.UsagePeriod(question) ?? AiUsagePeriod.Session;

    private static AiSkillMetric UsageMetric(string question) => Memory().IsMatch(question) ? AiSkillMetric.Memory :
        Gpu().IsMatch(question) ? AiSkillMetric.Gpu : Io().IsMatch(question) ? AiSkillMetric.Io : AiSkillMetric.Cpu;

    private static bool IsPeakQuestion(string question) =>
        PeakWord().IsMatch(question) && HistoryMetricName().IsMatch(question);

    private static IEnumerable<AiSkillMetric> PeakMetrics(string question, bool overviewWhenUnspecified = false)
    {
        var matches = HistoryMetricName().Matches(question);
        if (matches.Count == 0 && overviewWhenUnspecified)
            return [AiSkillMetric.Cpu, AiSkillMetric.Commit, AiSkillMetric.DiskLatency, AiSkillMetric.Gpu];
        var metrics = matches.Select(match =>
            match.Groups.Cast<Group>().Skip(1).First(group => group.Success).Name switch
            {
                "memory" => AiSkillMetric.Memory,
                "gpu" => AiSkillMetric.Gpu,
                "disk" => AiSkillMetric.Io,
                "latency" => AiSkillMetric.DiskLatency,
                "secondLatency" => AiSkillMetric.SecondaryDiskLatency,
                "secondDisk" => AiSkillMetric.SecondaryIo,
                "paging" => AiSkillMetric.Paging,
                "commit" => AiSkillMetric.Commit,
                "cpuTemperature" => AiSkillMetric.CpuTemperature,
                "gpuTemperature" => AiSkillMetric.GpuTemperature,
                "primaryTemperature" => AiSkillMetric.PrimaryDiskTemperature,
                "secondaryTemperature" => AiSkillMetric.SecondaryDiskTemperature,
                "cpuLimited" => AiSkillMetric.CpuPerformanceLimited,
                "gpuLimited" => AiSkillMetric.GpuThermalLimited,
                _ => AiSkillMetric.Cpu
            });
        // A temperature question about load needs the same device's utilization to line the two up.
        if (LoadWord().IsMatch(question))
            metrics = metrics.SelectMany(metric => metric switch
            {
                AiSkillMetric.CpuTemperature => [metric, AiSkillMetric.Cpu],
                AiSkillMetric.GpuTemperature => [metric, AiSkillMetric.Gpu],
                _ => new[] { metric }
            });
        return metrics.Distinct().DefaultIfEmpty(AiSkillMetric.Cpu);
    }

    [GeneratedRegex(@"\b(?:utili[sz]ation|usage|load|busy)\b", IgnoreCase)]
    private static partial Regex LoadWord();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:how busy|how much|what is|what are|what['’]s|what percent(?:age)?|(?:what|which) (?:(?:\d+|one|two|three|four|five|six|seven|eight|nine|ten)\s+)?(?:apps?|applications?|process(?:es)?|programs?)|show|give me|pull|get|check|report|can you|summarize|analy[sz]e|compare|rank|list)\b", IgnoreCase)]
    private static partial Regex DirectQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:" +
        @"is\s+(?:my|this)\s+(?:computer|pc|machine|system)\s+(?:performing|running)\s+(?:okay|ok|well|normally)\b|" +
        @"how\s+(?:is|has)\s+(?:my|this)\s+(?:computer|pc|machine|system)\s+(?:been\s+)?(?:performing|running)\b|" +
        @"(?:do|can)\s+you\s+see\s+(?:any\s+)?performance\s+(?:issues?|problems?)(?:\s+right\s+now)?\s*[?.!]?\s*$)",
        IgnoreCase)]
    private static partial Regex PerformanceOverview();

    [GeneratedRegex(@"^\s*(?:anything\s+I\s+should\s+(?:changes?|do)|what\s+should\s+I\s+change)\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex PerformanceAdvice();

    [GeneratedRegex(@"^\s*(?:the\s+)?(?:(?:most\s+)?recent|last|past)\s+24(?:\s*(?:hours?|hrs?|h))?\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex PerformanceDayReply();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:tell me about|what is|what['’]s)\s+my\s+|(?:show(?: me)?|check|report|summari[sz]e|analy[sz]e)\s+(?:(?:my|the|current|live)\s+)*)(?:process(?:es)?['’]?(?:\s+(?:cpu|gpu|memory|ram|disk|i/o))?\s+usage|usage\s+(?:by|of|for)\s+(?:my\s+)?process(?:es)?)\b", IgnoreCase)]
    private static partial Regex ProcessUsageQuestion();

    [GeneratedRegex(@"^\s*(?:proceed|go ahead|yes(?:,? please)?)\s*[.!]?\s*$", IgnoreCase)]
    private static partial Regex UsageConfirmation();

    [GeneratedRegex(@"^\s*(?:(?:is|are)\s+there\s+(?:any\s+)?(?:Windows\s+)?services?\s+(?:that\s+)?I\s+(?:should|can|could)\s+(?:disable|stop|turn off)|(?:which|what)\s+(?:Windows\s+)?services?\s+(?:should|can|could)\s+I\s+(?:disable|stop|turn off)|(?:should|can|could)\s+I\s+(?:disable|stop|turn off)\s+(?:any|some)\s+(?:Windows\s+)?services?)\b", IgnoreCase)]
    private static partial Regex ServiceAdviceQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:what|which)\s+(?:Windows\s+)?services?\b[^?.!]*\b(?:most|highest|busiest)\b|(?:show(?: me)?|list|rank)\s+(?:the\s+)?(?:top|busiest)\s+(?:\d+\s+)?(?:Windows\s+)?services?\b)", IgnoreCase)]
    private static partial Regex ServiceRankingQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:how busy is|show(?: me)?|check|what is|what['’]s)\s+(?:the\s+)?(?:" +
        @"(?:Windows\s+)?service\s+(?<prefix>[^?\r\n]{1,120}?)|(?<suffix>[^?\r\n]{1,120}?)\s+(?:Windows\s+)?service)" +
        @"(?:['’]s)?(?:\s+(?<metric>CPU|memory|RAM|disk|I/O)\b)?(?:\s+usage)?(?:\s+right now)?\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex NamedServiceQuestion();

    internal static string? BareServiceName(string question) =>
        BareServiceQuestion().Match(question) is { Success: true } match ? match.Groups["service"].Value.Trim() : null;

    [GeneratedRegex(@"^\s*(?:please\s+)?how busy is\s+(?<service>[^?\r\n]{1,120}?)(?:\s+right now)?\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex BareServiceQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:what|which)\s+(?:apps?\s+|programs?\s+)?(?:start|starts|launch|launches|run|runs)\s+(?:automatically\s+)?(?:at|on|after|with|when)\s+(?:sign[\s-]?in|log[\s-]?in|startup|boot|(?:I|Windows|my PC)\s+(?:sign in|log in|starts?|boots?))\b|" +
        @"(?:which|what)\s+(?:apps?|programs?)\s+(?:start|launch|run)\s+with\s+Windows\b|" +
        @"(?:show(?:\s+me)?|list|check|summari[sz]e|compare|what|which)\b[^?.!]*\b(?:start[\s-]?up (?:apps?|programs?|entries|load|impact)|sign[\s-]?in (?:apps?|load))\b)", IgnoreCase)]
    private static partial Regex StartupQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:how much\s+(?:network\s+)?(?:data\s+)?(?<total>did)\s+" +
        @"(?<past>[^?\r\n]{1,120}?)\s+(?:upload|download|send|receive)\b|" +
        @"how much\s+(?:network\s+)?(?:data\s+)?is\s+(?<live>[^?\r\n]{1,120}?)\s+(?:uploading|downloading|sending|receiving)\b)", IgnoreCase)]
    private static partial Regex NamedTrafficQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:show(?: me)?|check|report)\s+(?:the\s+)?network traffic\s+for\s+" +
        @"(?<app>[^?\r\n]{1,120}?)(?=\s+(?:(?:in|over|during|for)\s+(?:the\s+)?(?:last|past|previous)\s|right now\b|today\b|yesterday\b|since\b)|[?.!]\s*$|\s*$)",
        IgnoreCase)]
    private static partial Regex NamedTrafficLookup();

    [GeneratedRegex(@"\?\s+(?=\S)|" + QuestionConjunction +
        @"(?=(?:is|are|did|which|what|how|why|whether|show|check|list|tell me|give me|can you|(?:my\s+)?(?:" +
        OtherSharedTopic + @"))\b)", IgnoreCase)]
    private static partial Regex FollowUpQuestion();

    [GeneratedRegex(QuestionConjunction + @"(?=(?:my\s+)?(?:" + RecordedTopic + @")\b)", IgnoreCase)]
    private static partial Regex RecordedTopicBoundary();

    [GeneratedRegex(@"^(?:my\s+)?(?:" + RecordedTopic + "|" + OtherSharedTopic + @")\b", IgnoreCase)]
    private static partial Regex SharedVerbTopic();

    [GeneratedRegex(@"^\s*(?:please\s+)?how much\s+(?<metric>cpu(?: time)?|gpu(?: time)?|disk(?: i/o)?|i/o)\s+did\s+(?<app>[^?\r\n]{1,120}?)\s+(?:use|consume)\b", IgnoreCase)]
    private static partial Regex NamedUsageQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:show(?:\s+me)?|report|give me)\s+(?:the\s+)?(?<metric>app(?:lication)?|cpu(?: time)?|gpu(?: time)?|disk(?: i/o)?|i/o)\s+usage\s+for\s+(?!(?:the\s+)?(?:today|yesterday|this\s+(?:week|session)|last|past|previous|since|\d{4}-\d{2}-\d{2}|\d{1,2}/\d{1,2}/\d{4})\b)(?<app>[^?\r\n]{1,120}?)(?=\s+(?:today|yesterday|this week|(?:last|past|previous)\s|since\b|(?:over|for|during)\s+(?:the\s+)?(?:last|past|previous)\s|(?:on|for)\s+(?:\d{4}-\d{2}-\d{2}|\d{1,2}/\d{1,2}/\d{4})\b)|[?.!]\s*$|\s*$)", IgnoreCase)]
    private static partial Regex NamedUsageLookup();

    [GeneratedRegex(@"^\s*(?:(?:can|could|would)\s+you\s+)?(?:please\s+)?(?:(?:which|what|did|have any|has any|has)\s+(?:(?:any|my)\s+)?(?:apps?|applications?|programs?|anything)\b[^?!.]*\bcrash(?:ed|es|ing)?\b|(?:do you see|were there|have there been|show(?: me)?|list|check(?: for)?|summari[sz]e|find|any|plot|chart|graph)\s+(?:(?:a|the)\s+chart\s+of\s+)?(?:(?:any|recent|recorded|app(?:lication)?s?|program)\s+)*(?:crashes|crash\s+(?:counts?|history))\b)", IgnoreCase)]
    private static partial Regex CrashQuestion();

    [GeneratedRegex(@"^\s*(?:(?:can|could|would)\s+you\s+)?(?:please\s+)?(?:plot|chart|graph|show(?: me)?\s+(?:a|the)\s+chart\s+of)\s+(?:app(?:lication)?\s+)?(?:crashes|crash\s+(?:counts?|history))\s+for\s+(?!(?:today|yesterday|(?:the\s+)?(?:last|past|previous)\s|(?:all|each|every|my|any)\s+(?:app|application)s?\b|(?:on\s+)?\d{4}-\d{2}-\d{2}\b))(?<app>[^?\r\n]{1,120}?)(?=\s+(?:today|yesterday|(?:(?:over|during|for)\s+)?(?:the\s+)?(?:last|past|previous)\s|(?:on\s+)?\d{4}-\d{2}-\d{2}\b)|[?!]?\s*$)", IgnoreCase)]
    private static partial Regex NamedCrashChart();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:why\s+(?:did|does|is)|did|has)\s+" +
        @"(?!(?:my|this|that|the)\s+(?:computer|pc|machine|system|app(?:lication)?|program|(?:video|voice)\s+call|online\s+(?:meeting|game))\b|" +
        @"(?:it|this|that)\s+(?:keep|crash|hang|freez|froze|stop|not))(?<app>[^?\r\n]{1,120}?)\s+(?:keep\s+)?(?:crash(?:ed|ing)?|hang(?:ing)?|freez(?:e|ing)|froze|(?:stop(?:ped)?|not)\s+responding)\b", IgnoreCase)]
    private static partial Regex NamedFailureQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:why|is|was|has|did|check|show|report|summari[sz]e|analy[sz]e)\b[^?!.]*(?<!bluetooth\s)\b(?:network|internet|connection|wi-fi|wifi)\b(?!\s+(?:" +
        NetworkNamedItem + @")s?\b)[^?!.]*\b(?:lag\w*|slow\w*|dropp?\w*|disconnect\w*|latency|timeouts?|reliability|packet loss)\b", IgnoreCase)]
    private static partial Regex ReliabilityQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:why\s+(?:is|was|does|did)|is)\s+(?:my|this|the)\s+(?:computer|pc|machine|system)\b[^?!.]*\b(?:slow\w*|lag\w*|freez\w*|frozen|unresponsive)\b|diagnose\s+(?:(?:my|this|the)\s+)?(?:slowdown|freeze)\b|" +
        @"(?:why\s+(?:was|is|did|does)|was|did)\s+(?:(?:my|the|this)\s+)?(?:video call|voice call|online meeting|online game)\b[^?!.]*\b(?:choppy|stutter\w*|lag\w*|freez\w*|froze|dropp?\w*)\b)", IgnoreCase)]
    private static partial Regex SlowdownQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:is|are)\s+(?:(?:my|the|this)\s+)?(?:(?:disk|drive|ssd|hdd|storage)\s+(?:slow|lagging)|" +
        Processor + @"\s+(?:hot|overheating))|how hot is\s+(?:(?:my|the|this)\s+)?" + Processor +
        @"|(?:(?:what is|what['’]s)\s+(?:my\s+|the current\s+)|(?:show(?: me)?|check|report|get)\s+(?:(?:my|the|current)\s+)*)(?:" +
        RecordedTopic + @"|system health))\b", IgnoreCase)]
    private static partial Regex HealthQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:(?:what\s+(?:is|are)|what['’]s|show(?:\s+me)?|check|report|get)\s+(?:(?:my|the|current)\s+)*" +
        GpuDetailTopic + @")|how\s+fast\s+is\s+(?:(?:my|the)\s+)?(?:gpu|graphics card)(?:['’]s)?\s+fan)\b", IgnoreCase)]
    private static partial Regex GpuDetailsQuestion();

    [GeneratedRegex(@"^\s*(?:(?:can|could|would)\s+you\s+)?(?:please\s+)?(?:(?:how|summari[sz]e|describe|what|show|check|report|get|give me|plot|chart|graph)\b[^?!.]*?\b)?" +
        @"(?:(?:(?<gpu>gpu)|cpu|processor)\s+temp(?:erature)?s?|(?<latency>(?:(?:(?<secondary>secondary|second)|primary)\s+)?" +
        DiskLatencyTopic + @"))\b", IgnoreCase)]
    private static partial Regex DayAndWeekTrendQuestion();

    [GeneratedRegex(@"\b(?:what happened|(?:recorded|recording|capture|history|readings)\b|what was (?:using|happening|running)|what were (?:the|my)|how busy (?:was|were)|which (?:apps|processes) (?:were|used))\b", IgnoreCase)]
    private static partial Regex HistoryQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:look\s+back(?:\s+(?:over|at))?\s+)?(?:the\s+)?(?:last|past|previous)\s+" +
        @"(?:\w+\s+(?:min(?:ute)?s?|hours?|hrs?|days?)|hour|day)(?:[.,]?\s+today)?\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex RollingHistoryPrompt();

    [GeneratedRegex(@"\b(?:peaks?|spikes?)\b", IgnoreCase)]
    private static partial Regex PeakWord();

    [GeneratedRegex(@"\b(?:(?<secondLatency>(?:second|secondary)\s+" + DiskLatencyTopic + @")|" +
        @"(?<secondaryTemperature>(?:second|secondary)\s+(?:disk|drive)\s+temp(?:erature)?s?)|" +
        @"(?<primaryTemperature>(?:primary\s+)?(?:disk|drive)\s+temp(?:erature)?s?)|" +
        @"(?<cpuLimited>cpu\s+performance\s+limit(?:ed|s)?)|(?<gpuLimited>gpu\s+thermal\s+limit(?:ed|s)?)|" +
        @"(?<secondDisk>(?:second|secondary)\s+(?:disk|drive)s?)|" +
        @"(?<latency>" + DiskLatencyTopic + @")|(?<cpuTemperature>(?:cpu|processor)\s+temp(?:erature)?s?)|" +
        @"(?<gpuTemperature>gpu\s+temp(?:erature)?s?)|(?<commit>(?:memory\s+)?commit(?:ted)?(?:\s+(?:utilization|memory|charge))?)|" +
        @"(?<paging>paging(?:\s+reads?)?)|(?<memory>memory|ram)|(?<gpu>gpu|graphics card)|(?<disk>disk)|(?<cpu>cpu|processor))\b", IgnoreCase)]
    private static partial Regex HistoryMetricName();

    [GeneratedRegex(@"\b(?:what happened|what was happening|history|recorded readings)\b", IgnoreCase)]
    private static partial Regex ExplicitHistoryQuestion();

    [GeneratedRegex(@"(?<![0-9])[0-9]{4}-[0-9]{2}-[0-9]{2}(?![0-9])", IgnoreCase)]
    private static partial Regex HistoryDate();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:show|list|pull|get|summari[sz]e)\s+(?:me\s+)?(?:my\s+)?hardware (?:info(?:rmation)?|spec(?:ification)?s?)\b|(?:what|which|show|list|can you)\b[^?.!]*\b(?:my|this)\s+(?:computer|pc|machine)(?:['’]s)?\s+(?:hardware|specs)\b|(?:what|which) (?:cpu|processor|gpu|graphics card|motherboard)\s+(?:do I have|is installed)\b|how much (?:ram|memory)\s+(?:is installed|do I have)\b)", IgnoreCase)]
    private static partial Regex HardwareQuestion();

    [GeneratedRegex(@"\b(?:apps?|applications?|process(?:es)?|programs?)\b[^?.!]*\b(?:(?:sending|sent)\s+or\s+(?:receiving|received)|(?:receiving|received)\s+or\s+(?:sending|sent)|network (?:traffic|data|bandwidth)|bandwidth|upload\w*|download\w*|(?:sending|receiving|sent|received)\s+(?:the most|data|bytes|traffic))\b|\b(?:network (?:traffic|usage)|upload\w*|download\w*|bandwidth)\b[^?.!]*\b(?:by|per|for)\s+(?:apps?|process(?:es)?|programs?)\b|" +
        @"\b(?:(?:apps?|applications?|process(?:es)?|programs?)\b[^?.!]*|what(?:['’]s| is)\s+)\bus(?:e|es|ed|ing)\s+(?:(?:up|all|most|of|the|my|and|cpu|processor|memory|ram|disk|gpu)[\s,]+)*(?:network|internet|wi-?fi|bandwidth|(?<=\bmost\s+)data)\b" +
        @"(?!\s+(?:" + NetworkNamedItem + @"|adapter|card|driver|service|port|account)s?\b)|" +
        @"\b(?:apps|applications|processes|programs)\s+by\s+network\b", IgnoreCase)]
    private static partial Regex NetworkRanking();

    [GeneratedRegex(@"\b" + RankedResource + @"(?:(?:\s*,\s*(?:and\s+)?|\s+and\s+)" + RankedResource + @")+\b", IgnoreCase)]
    private static partial Regex ResourceList();

    [GeneratedRegex(@"\b(?:totals?|total bytes|sent|received|uploaded|downloaded|since start|(?:last|past|previous) \w+ min(?:ute)?s?|since (?:the )?(?:session start|winmon started|monitoring started))\b", IgnoreCase)]
    private static partial Regex NetworkTotals();

    [GeneratedRegex(@"\b(?:(?:current|live)\s+(?:(?:system|pc|winmon|resource)\s+)?readings|live performance)\b", IgnoreCase)]
    private static partial Regex LiveReadings();

    [GeneratedRegex(@"\b(?:right now|currently|current|at the moment)\b", IgnoreCase)]
    private static partial Regex CurrentTime();

    [GeneratedRegex(@"\b(?:my pc|this pc|my computer|this computer|my machine|this machine|cpu|memory|ram|disk|network|gpu|i/o)\b", IgnoreCase)]
    private static partial Regex ResourceQuestion();

    [GeneratedRegex(@"\b(?:what(?:['’]s| is)|(?:which|what)\s+(?:(?:\d+|one|two|three|four|five|six|seven|eight|nine|ten)\s+)?(?:apps?|applications?|process(?:es)?|programs?))\b[^?.!]*\b(?:using|used|consumed)\b[^?.!]*\b(?:most|highest)\b|\b(?:top|busiest)\s+(?:\d+\s+)?(?:apps?|applications?|process(?:es)?|programs?)\b", IgnoreCase)]
    private static partial Regex AppRanking();

    [GeneratedRegex(@"\btop\s+(?:\d+\s+)?cpu\s+users?\b", IgnoreCase)]
    private static partial Regex CpuUserRanking();

    [GeneratedRegex(@"\b(?:is\s+using|are\s+using|what['’]s\s+using|(?:top|busiest)\s+(?:\d+\s+)?processes)\b", IgnoreCase)]
    private static partial Regex LiveRanking();

    [GeneratedRegex(@"\b(?:app(?:lication)? usage|usage totals|per-app totals|total cpu time|total gpu time)\b", IgnoreCase)]
    private static partial Regex UsageTotals();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:do\s+I\s+need\s+more\s+RAM|" +
        @"how\s+much\s+(?:available\s+(?:RAM|memory)\s+do\s+I\s+have|(?:RAM|memory)\s+is\s+available)|" +
        @"(?:show(?:\s+me)?|check|report)\s+(?:my\s+)?(?:current\s+|live\s+)?(?:memory\s+pressure|(?:available\s+(?:RAM|memory))|(?:memory\s+)?commit(?:ted\s+memory)?|paging(?:\s+reads)?))" +
        @"(?:\s+right\s+now)?\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex MemoryPressureQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:how\s+much\s+(?:GPU\s+memory|VRAM)\s+(?:am\s+I\s+using|is\s+(?:in\s+use|being\s+used|used))|" +
        @"(?:show(?:\s+me)?|check|report)\s+(?:my\s+)?(?:current\s+|live\s+)?(?:GPU\s+memory|VRAM)(?:\s+usage)?|" +
        @"(?:what(?:['’]s|\s+is)|(?:which|what)\s+(?:apps?|applications?|programs?|process(?:es)?)\s+(?:is|are))\s+(?:using|filling|taking)\s+" +
        @"(?:(?:up|all|most|of|the|my)\s+)*(?:GPU\s+memory|VRAM)|" +
        @"(?:show|list)\s+(?:me\s+)?(?:the\s+)?top\s+(?:apps|processes)\s+by\s+(?:GPU\s+memory|VRAM))" +
        @"(?:\s+right\s+now)?\s*[?.!]?\s*$", IgnoreCase)]
    private static partial Regex GpuMemoryQuestion();

    [GeneratedRegex(@"\b(?:memory|ram)\b", IgnoreCase)]
    private static partial Regex Memory();
    [GeneratedRegex(@"\bgpu\b", IgnoreCase)]
    private static partial Regex Gpu();
    [GeneratedRegex(@"\b(?:disk|i/o)\b", IgnoreCase)]
    private static partial Regex Io();
    [GeneratedRegex(@"\byesterday\b", IgnoreCase)]
    private static partial Regex Yesterday();
}
