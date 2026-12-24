using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal sealed record AiSavedIncidentQuery(int Limit, bool Compare, string Resource, DateOnly? Day,
    AiIncidentPair? Pair = null, CaptureMetric? ComparisonMetric = null, int Page = 1, string? AnalysisId = null,
    int? DetailPage = null);

internal sealed record AiIncidentPair(string First, string Second)
{
    internal bool IsValid => AiSavedIncidents.IsIncidentId(First) && AiSavedIncidents.IsIncidentId(Second) &&
        !string.Equals(First, Second, StringComparison.OrdinalIgnoreCase);
}

internal sealed record AiSavedIncidentReadout(string Text, bool HasData, AiIncidentPair? MetricChoice = null);

internal static partial class AiSavedIncidents
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Resource = @"cpu temperature|gpu temperature|cpu|gpu|memory commit|memory|paging(?: reads)?|network|" +
        @"(?:(?:primary|secondary) )?disk(?: latency| activity)?";
    private const string IncidentId = "[0-9a-f]{8}";
    private static readonly (CaptureMetric Metric, string[] Names)[] ComparisonMetrics =
    [
        (CaptureMetric.Cpu, ["cpu", "system cpu", "cpu usage", "cpu utilization"]),
        (CaptureMetric.Gpu, ["gpu", "gpu usage", "gpu utilization", "gpu busiest engine"]),
        (CaptureMetric.Memory, ["ram", "memory", "ram usage", "physical memory"]),
        (CaptureMetric.CommitUtilizationPercent, ["memory commit", "commit", "commit utilization", "committed memory"]),
        (CaptureMetric.PagingReadsPerSecond, ["paging", "paging reads", "paging reads per second", "paging reads / sec"]),
        (CaptureMetric.CpuTemperature, ["cpu temperature", "cpu temp"]),
        (CaptureMetric.GpuTemperature, ["gpu temperature", "gpu temp"]),
        (CaptureMetric.PrimaryDisk, ["primary disk activity", "disk activity", "disk"]),
        (CaptureMetric.SecondaryDisk, ["secondary disk activity", "secondary disk", "second drive"]),
        (CaptureMetric.PrimaryDiskLatency, ["primary disk latency", "disk latency"]),
        (CaptureMetric.SecondaryDiskLatency, ["secondary disk latency"]),
        (CaptureMetric.Network, ["network", "network throughput", "network traffic"])
    ];
    internal const string AnswerGuidance =
        "Use only the saved incident results below. Include the incident IDs when listing search matches. " +
        "State the recorded selection times and distinguish trigger readings from the metric chosen for comparison. " +
        "For a comparison, describe the change from the older recording to the newer one and the observed sample counts. " +
        "For an analysis, explain the observations around the recorded selection, including each source's coverage. " +
        "Keep unavailable readings explicit. Treat these as recorded snapshots, not current readings or proof of causation.";

    internal static bool Matches(string question) =>
        IncidentQuestion().IsMatch(question) || SpecificComparison().IsMatch(question) || AnalyzeIncident().IsMatch(question) ||
        InspectIncident().IsMatch(question);

    internal static bool IsIncidentId(string? id) => id is { Length: 8 } && id.All(char.IsAsciiHexDigit);

    internal static string? MetricFollowUp(string prompt, AiIncidentPair? pair)
    {
        if (pair is not { IsValid: true }) return null;
        var metric = UseMetric().Match(prompt) is { Success: true } choice
            ? choice.Groups["metric"].Value.Trim()
            : prompt.Trim().TrimEnd('?', '.', '!').Trim();
        return ReadMetric(metric) is not null
            ? $"Compare incident #{pair.First} and #{pair.Second} using {metric}" : null;
    }

    private static CaptureMetric? ReadMetric(string text)
    {
        foreach (var (metric, names) in ComparisonMetrics)
            if (names.Contains(text, StringComparer.OrdinalIgnoreCase)) return metric;
        return null;
    }

    internal static AiQuestionRange? Resolve(string prompt, DateTimeOffset now, TimeZoneInfo zone)
    {
        var clauses = AiDataIntent.Split(prompt).Where(Matches).ToArray();
        if (clauses.Length != 1) return null;
        var question = clauses[0].Trim();
        if (InspectIncident().Match(question) is { Success: true } inspection)
        {
            var detailPage = inspection.Groups["page"].Success
                ? int.Parse(inspection.Groups["page"].Value, CultureInfo.InvariantCulture) : 1;
            return detailPage > 0 ? new(SavedIncidents: new(1, false, "", null,
                AnalysisId: inspection.Groups["id"].Value.ToUpperInvariant(), DetailPage: detailPage)) : null;
        }
        if (AnalyzeIncident().Match(question) is { Success: true } analysis)
            return new(SavedIncidents: new(1, false, "", null, AnalysisId: analysis.Groups["id"].Value.ToUpperInvariant()));
        if (LatestTrigger().IsMatch(question)) return new(SavedIncidents: new(1, false, "", null));
        if (SpecificComparison().Match(question) is { Success: true } specific)
        {
            var pair = new AiIncidentPair(specific.Groups["first"].Value.ToUpperInvariant(),
                specific.Groups["second"].Value.ToUpperInvariant());
            var metric = ReadMetric(specific.Groups["metric"].Value.Trim());
            return pair.IsValid && (!specific.Groups["metric"].Success || metric is not null)
                ? new(SavedIncidents: new(2, true, "", null, pair, metric)) : null;
        }
        return Query().Match(question) is { Success: true } search ? ResolveSearch(search, now, zone) : null;
    }

    private static AiQuestionRange? ResolveSearch(System.Text.RegularExpressions.Match match, DateTimeOffset now, TimeZoneInfo zone)
    {
        var compare = match.Groups["compare"].Success;
        var limit = match.Groups["count"].Value.ToLowerInvariant() switch
        {
            "one" or "1" => 1,
            "two" or "2" => 2,
            "three" or "3" => 3,
            "four" or "4" => 4,
            "five" or "5" => 5,
            _ => match.Groups["latest"].Success && !compare ? 1 : compare ? 2 : 5
        };
        if (compare && limit != 2) return null;
        var comparisonMetric = ReadMetric(match.Groups["metric"].Value.Trim());
        if (match.Groups["metric"].Success && (!compare || comparisonMetric is null)) return null;
        var page = 1;
        if (match.Groups["page"].Success &&
            (compare || !int.TryParse(match.Groups["page"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out page) ||
             page < 1 || (page - 1) * limit >= WinMon.Monitoring.CaptureReports.Keep)) return null;

        var date = match.Groups["day"].Value;
        var day = ReadDay(date, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime));
        if (date.Length > 0 && day is null) return null;
        return new(SavedIncidents: new(limit, compare, match.Groups["resource"].Value.ToLowerInvariant(), day,
            ComparisonMetric: comparisonMetric, Page: page));
    }

    private static DateOnly? ReadDay(string date, DateOnly today) => date.ToLowerInvariant() switch
    {
        "today" => today,
        "yesterday" => today.AddDays(-1),
        _ when DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
            out var parsed) && parsed <= today => parsed,
        _ => null
    };

    internal static AiSavedIncidentReadout Read(string folder, AiSavedIncidentQuery query, TimeZoneInfo zone,
        CancellationToken token)
    {
        FlightRecorderWindow.SavedIncidentRow[] files;
        try
        {
            files = FlightRecorderWindow.ListSavedIncidents(folder, token);
        }
        catch (Exception error) when (FlightRecorderWindow.IsSavedIncidentReadError(error))
        {
            return new(Strings.SavedIncidentsFolderUnavailable, false);
        }
        if (files.Length == 0) return new(Strings.SavedIncidentsEmpty, false);

        var candidates = files.Select(file => (File: file, Id: IdFor(file))).ToArray();
        if (query.AnalysisId is { } analysisId)
        {
            var matchesById = candidates.Where(item => item.Id == analysisId).ToArray();
            if (matchesById.Length != 1 || Load(matchesById[0].File, token) is not { SelectedIndex: >= 0 } recording)
                return new(Strings.AiIncidentSelectionUnavailable, false);
            return query.DetailPage is { } page ? InspectRecording(recording, analysisId, page, zone, token) :
                AnalyzeRecording(recording, analysisId, token);
        }
        if (query.Pair is { } requested)
        {
            candidates = candidates.Where(item => item.Id == requested.First || item.Id == requested.Second).ToArray();
            if (candidates.Length != 2 || candidates[0].Id == candidates[1].Id)
                return new(Strings.AiIncidentSelectionUnavailable, false);
        }

        var (matches, unreadable) = FindMatches(candidates, query, zone, token);
        var incomplete = unreadable > 0 ? "\n" + Strings.Format(Strings.AiIncidentUnreadable, unreadable) : "";
        if (query.Pair is not null && matches.Count < 2) return new(Strings.AiIncidentSelectionUnavailable + incomplete, false);
        if (matches.Count == 0) return new(Strings.AiIncidentNone + incomplete, false);
        if (query.Compare && matches.Count < 2) return new(Strings.AiIncidentNeedTwo + incomplete, false);

        var lines = new List<string> { Strings.SavedIncidents };
        if (query.Compare)
        {
            var needsMetric = query.ComparisonMetric is null &&
                (matches[0].Metric != matches[1].Metric || matches[0].TriggerMetric != matches[1].TriggerMetric);
            if (needsMetric || matches.Any(match => match.Summary!.ObservedCount == 0))
                return ChooseMetric(matches[1], matches[0], incomplete, needsMetric, token);
            var metric = query.ComparisonMetric ?? matches[0].Metric;
            lines.Add(CaptureReportText.MetricName(metric, new ResourceSample()));
            foreach (var match in matches.AsEnumerable().Reverse())
            {
                lines.Add(Describe(match));
                AddComparison(lines, match.Summary!, metric, zone);
            }
        }
        else
        {
            lines.AddRange(matches.Select(Describe));
        }
        return new(string.Join("\n", lines) + incomplete, true,
            query.Compare ? new(matches[1].Id, matches[0].Id) : null);
    }

    /// <summary>The requested page of matches, newest recording first, and how many files could not be read.</summary>
    private static (List<Match> Matches, int Unreadable) FindMatches(
        (FlightRecorderWindow.SavedIncidentRow File, string Id)[] candidates, AiSavedIncidentQuery query, TimeZoneInfo zone,
        CancellationToken token)
    {
        var matches = new List<Match>();
        var limit = query.Limit * query.Page;
        var unreadable = 0;
        foreach (var (file, id) in candidates)
        {
            // Files come newest-written first and an incident is saved after it happens, so older files cannot
            // displace a full page of matches.
            if (matches.Count == limit && new DateTimeOffset(file.LastWriteUtc, TimeSpan.Zero) < matches[^1].At) break;
            if (Load(file, token) is not { } recording)
            {
                unreadable++;
                continue;
            }
            if (recording.SelectedIndex < 0) continue;
            var selected = recording.Observations[recording.SelectedIndex].Sample;
            var at = TimeZoneInfo.ConvertTime(selected.Timestamp, zone);
            if (query.Day is { } day && DateOnly.FromDateTime(at.DateTime) != day ||
                !MatchesResource(query.Resource, recording.Trigger?.Metric ?? recording.Metric) ||
                matches.Count == limit && at < matches[^1].At) continue;

            var trigger = recording.Trigger;
            var metric = trigger?.Metric ?? recording.Metric;
            // Use the generic metric labels. Paths, device names, probe targets and process names stay local.
            var label = CaptureReportText.MetricName(metric, new ResourceSample());
            if (trigger is not null) label += $" · {CaptureReportText.Value(metric, trigger.Value)}";
            var summary = query.Compare
                ? IncidentTimeline.SummarizeResource(recording, query.ComparisonMetric ?? recording.Metric) : null;
            matches.Add(new(file, id, at, label, metric, recording.Metric, summary));
            matches = matches.OrderByDescending(item => item.At).Take(limit).ToList();
        }

        return (matches.Skip((query.Page - 1) * query.Limit).ToList(), unreadable);
    }

    private static AiSavedIncidentReadout AnalyzeRecording(IncidentRecording recording, string id, CancellationToken token)
    {
        var samples = recording.Observations.Select(row => row.Sample).ToArray();
        var sample = samples[recording.SelectedIndex];
        var traffic = recording.Observations.Where(row => row.Network is { AllProcesses: false })
            .Select(row => new ConnectionCapture(row.Sample, null, row.Owners, row.Network)).ToArray();
        var bySample = traffic.ToDictionary(row => SampleKey.Of(row.Sample));
        var metric = recording.Metric;
        var comparison = IncidentTimeline.Compare(samples, sample, metric, bySample);
        var evidence = new AiSavedIncidentEvidence(comparison, recording.WindowsEvents, recording.DiskTrace);
        var selection = new AiSpikeSelection(sample.Timestamp, samples, metric, evidence, traffic);
        token.ThrowIfCancellationRequested();
        var summary = AiSlowdown.Correlate(samples, traffic, null, sample.Timestamp.AddSeconds(-30),
            sample.Timestamp.AddSeconds(15), selection);
        var trigger = recording.Trigger is { } rule
            ? $" · {CaptureReportText.MetricName(rule.Metric, new ResourceSample())} · {CaptureReportText.Value(rule.Metric, rule.Value)}"
            : "";
        return new($"#{id}{trigger}\n\n{summary}", true);
    }

    private static AiSavedIncidentReadout InspectRecording(IncidentRecording recording, string id, int page,
        TimeZoneInfo zone, CancellationToken token)
    {
        const int pageSize = 15;
        var count = recording.Observations.Length;
        if (page < 1 || page > (count + pageSize - 1) / pageSize)
            return new(Strings.AiIncidentSelectionUnavailable, false);
        var start = (page - 1) * pageSize;
        var end = Math.Min(count, start + pageSize);
        var selected = recording.Observations[recording.SelectedIndex].Sample;
        var lines = new List<string>
        {
            $"#{id} · {start + 1}–{end} / {count}",
            Strings.Format(Strings.AiSlowdownSelectedTime,
                TimeZoneInfo.ConvertTime(selected.Timestamp, zone).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture))
        };
        var metrics = new[] { CaptureMetric.Cpu, CaptureMetric.Memory, CaptureMetric.CommitUtilizationPercent,
            CaptureMetric.Gpu, CaptureMetric.PrimaryDiskLatency, CaptureMetric.PagingReadsPerSecond };
        for (var index = start; index < end; index++)
        {
            token.ThrowIfCancellationRequested();
            var row = recording.Observations[index];
            var sample = row.Sample;
            var values = metrics.Select(metric =>
                $"{CaptureReportText.MetricName(metric, new ResourceSample())}: " +
                (!sample.IsGap && CaptureRules.Value(metric, sample) is { } value
                    ? CaptureReportText.Value(metric, value) : Strings.Unavailable));
            var at = TimeZoneInfo.ConvertTime(sample.Timestamp, zone).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
            lines.Add($"{index + 1}. {at} · {string.Join(" · ", values)}");
            if (sample.IsGap || sample.ResourceOnly) continue;
            var leaders = IncidentTimeline.ProcessReadings(sample, CaptureMetric.Cpu).Where(process => process.Value.HasValue)
                .Take(3).Select(process => $"{AiSkillData.PublicName(process.Process.Name)}: {CaptureReportText.Value(CaptureMetric.Cpu, process.Value!.Value)}")
                .ToArray();
            lines.Add($"{Strings.ProcessesTab} · {Strings.CPU}: {(leaders.Length > 0 ? string.Join(", ", leaders) : Strings.Unavailable)}");
            lines.Add($"{Strings.ProcessStartedLabel}: {row.Started?.Count.ToString(CultureInfo.CurrentCulture) ?? Strings.Unavailable} · " +
                $"{Strings.ProcessExited}: {row.Stopped?.Count.ToString(CultureInfo.CurrentCulture) ?? Strings.Unavailable}");
        }
        return new(string.Join("\n", lines), true);
    }

    private static AiSavedIncidentReadout ChooseMetric(Match older, Match newer, string incomplete, bool needsMetric,
        CancellationToken token)
    {
        var olderMetrics = ObservedMetrics(older.File, token);
        var newerMetrics = ObservedMetrics(newer.File, token);
        if (olderMetrics is null || newerMetrics is null) return new(Strings.AiIncidentSelectionUnavailable + incomplete, false);
        var common = olderMetrics.Intersect(newerMetrics).ToArray();
        var heading = needsMetric ? Strings.AiIncidentDifferentMetrics : Strings.AiIncidentMetricUnavailable;
        var prefix = $"{heading}\n\n{Describe(older)}\n{Describe(newer)}\n\n";
        if (common.Length == 0) return new(prefix + Strings.AiIncidentNoCommonMetric + incomplete, false);
        return new(prefix + Strings.Format(Strings.AiIncidentCommonMetrics, string.Join(", ", common)) + incomplete,
            false, new(older.Id, newer.Id));
    }

    private static string[]? ObservedMetrics(FlightRecorderWindow.SavedIncidentRow file, CancellationToken token)
    {
        if (Load(file, token) is not { SelectedIndex: >= 0 } recording) return null;
        var observed = new HashSet<CaptureMetric>();
        foreach (var row in recording.Observations)
        {
            token.ThrowIfCancellationRequested();
            if (row.Sample.IsGap) continue;
            foreach (var (metric, _) in ComparisonMetrics)
                if (!observed.Contains(metric) && CaptureRules.Value(metric, row.Sample) is { } value && double.IsFinite(value))
                    observed.Add(metric);
            if (observed.Count == ComparisonMetrics.Length) break;
        }
        return ComparisonMetrics.Where(option => observed.Contains(option.Metric)).Select(option => option.Names[0]).ToArray();
    }

    private static IncidentRecording? Load(FlightRecorderWindow.SavedIncidentRow file, CancellationToken token)
    {
        try
        {
            var recording = IncidentRecording.Load(file.Path, token);
            return System.IO.File.GetLastWriteTimeUtc(file.Path) == file.LastWriteUtc ? recording : null;
        }
        catch (Exception error) when (FlightRecorderWindow.IsSavedIncidentReadError(error))
        {
            return null;
        }
    }

    internal static string IdFor(FlightRecorderWindow.SavedIncidentRow file)
    {
        // Local file identities survive a new search and change when the file is replaced.
        var identity = FormattableString.Invariant($"{file.Path.ToUpperInvariant()}\n{file.LastWriteUtc.Ticks}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0, 4));
    }

    private static string Describe(Match match) => $"#{match.Id} · {Stamp(match.At)} · {match.Trigger}";

    private static string Stamp(DateTimeOffset at) => at.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    private static void AddComparison(List<string> lines, IncidentTimeline.ResourceSummary summary, CaptureMetric metric,
        TimeZoneInfo zone)
    {
        string Value(double? value) => value is { } number ? CaptureReportText.Value(metric, number) : Strings.Unavailable;
        string Period(IncidentTimeline.Reading reading) => reading.Average is { } value
            ? Strings.Format(Strings.FlightRecorderObservedMean, Value(value), reading.Observations)
            : Strings.Unavailable;

        lines.Add(Strings.Format(Strings.AiIncidentCoverage, summary.ObservedCount, summary.TotalObservations, summary.GapCount));
        var peak = summary.PeakUtc is { } at ? $"{Value(summary.Peak)} ({Stamp(TimeZoneInfo.ConvertTime(at, zone))})"
            : Strings.Unavailable;
        lines.Add(Strings.Format(Strings.AiHistoryMetric, Value(summary.Average), peak));
        lines.Add($"{Strings.FlightRecorderBefore} {Period(summary.Before)} · " +
                  $"{Strings.FlightRecorderDuring} {Period(summary.During)} · {Strings.FlightRecorderAfter} {Period(summary.After)}");
    }

    /// <summary>The trigger metrics each resource name in a question covers.</summary>
    private static readonly Dictionary<string, CaptureMetric[]> ResourceMetrics = new()
    {
        ["cpu"] = [CaptureMetric.Cpu, CaptureMetric.Process, CaptureMetric.ApplicationCpu, CaptureMetric.ServiceCpu],
        ["cpu temperature"] = [CaptureMetric.CpuTemperature],
        ["gpu"] = [CaptureMetric.Gpu],
        ["gpu temperature"] = [CaptureMetric.GpuTemperature],
        ["memory"] = [CaptureMetric.Memory, CaptureMetric.ApplicationMemory, CaptureMetric.ServiceMemory,
            CaptureMetric.CommitUtilizationPercent, CaptureMetric.PagingReadsPerSecond],
        ["memory commit"] = [CaptureMetric.CommitUtilizationPercent],
        ["paging"] = [CaptureMetric.PagingReadsPerSecond],
        ["paging reads"] = [CaptureMetric.PagingReadsPerSecond],
        ["network"] = [CaptureMetric.Network, CaptureMetric.ApplicationNetwork, CaptureMetric.ServiceNetwork,
            CaptureMetric.NetworkProbeLatency, CaptureMetric.NetworkProbeTimeout],
        ["disk"] = [CaptureMetric.PrimaryDisk, CaptureMetric.SecondaryDisk, CaptureMetric.PrimaryDiskLatency,
            CaptureMetric.SecondaryDiskLatency],
        ["disk latency"] = [CaptureMetric.PrimaryDiskLatency, CaptureMetric.SecondaryDiskLatency],
        ["disk activity"] = [CaptureMetric.PrimaryDisk, CaptureMetric.SecondaryDisk],
        ["primary disk"] = [CaptureMetric.PrimaryDisk, CaptureMetric.PrimaryDiskLatency],
        ["secondary disk"] = [CaptureMetric.SecondaryDisk, CaptureMetric.SecondaryDiskLatency],
        ["primary disk latency"] = [CaptureMetric.PrimaryDiskLatency],
        ["secondary disk latency"] = [CaptureMetric.SecondaryDiskLatency],
        ["primary disk activity"] = [CaptureMetric.PrimaryDisk],
        ["secondary disk activity"] = [CaptureMetric.SecondaryDisk]
    };

    internal static bool MatchesResource(string resource, CaptureMetric metric) =>
        resource.Length == 0 || ResourceMetrics.TryGetValue(resource, out var metrics) && metrics.Contains(metric);

    private sealed record Match(FlightRecorderWindow.SavedIncidentRow File, string Id, DateTimeOffset At, string Trigger,
        CaptureMetric TriggerMetric, CaptureMetric Metric, IncidentTimeline.ResourceSummary? Summary);

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:find|search(?:\s+for)?|list|show(?:\s+me)?|compare|what triggered)\s+" +
        @"(?:(?:my|the)\s+)?(?:(?:latest|last|most recent)\s+)?(?:(?:\d+|one|two|three|four|five)\s+)?" +
        @"(?:saved\s+)?(?:(?:" + Resource + @")\s+)?(?:incidents?|captures?)\b(?!\s+cards?\b))", Options)]
    private static partial Regex IncidentQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?what triggered (?:my |the )?(?:latest|last|most recent) (?:saved )?(?:incident|capture)[?.!]?\s*$", Options)]
    private static partial Regex LatestTrigger();

    [GeneratedRegex(@"^\s*(?:[‘“]\s*)?(?:please\s+)?(?:analy[sz]e|explain|summari[sz]e)\s+(?:the\s+)?(?:saved\s+)?" +
        @"(?:incident|capture)\s+#?(?<id>" + IncidentId + @")\s*[?.!]?(?:\s*[‘’“”][?.!]?)?\s*$", Options)]
    private static partial Regex AnalyzeIncident();

    [GeneratedRegex(@"^\s*(?:please\s+)?inspect\s+(?:saved\s+)?incident\s+#?(?<id>" + IncidentId +
        @")(?:\s+page\s+(?<page>[0-9]{1,3}))?\s*[?.!]?\s*$", Options)]
    private static partial Regex InspectIncident();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?<compare>compare)|find|search(?:\s+for)?|list|show(?:\s+me)?)\s+" +
        @"(?:(?:my|the)\s+)?(?:(?<latest>latest|last|most recent)\s+)?(?:(?<count>[1-5]|one|two|three|four|five)\s+)?" +
        @"(?:saved\s+)?(?:(?<resource>" + Resource + @")\s+)?(?:incidents?|captures?)" +
        @"(?:\s+(?:(?:on|from)\s+)?(?<day>today|yesterday|\d{4}-\d{2}-\d{2}))?" +
        @"(?:\s+page\s+(?<page>\d{1,3}))?" +
        @"(?:\s+using\s+(?<metric>[\w /-]{1,60}))?\s*[?.!]?\s*$", Options)]
    private static partial Regex Query();

    [GeneratedRegex(@"^\s*(?:please\s+)?compare\s+(?:(?:the\s+)?(?:saved\s+)?incidents?\s+)?#?(?<first>" + IncidentId +
        @")\s+(?:and|with|to|vs\.?)\s+(?:(?:saved\s+)?incident\s+)?#?(?<second>" + IncidentId +
        @")(?:\s+using\s+(?<metric>[\w /-]{1,60}))?\s*[?.!]?\s*$", Options)]
    private static partial Regex SpecificComparison();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:use|compare using)\s+(?<metric>[\w /-]{1,60})\s*[?.!]?\s*$", Options)]
    private static partial Regex UseMetric();
}
