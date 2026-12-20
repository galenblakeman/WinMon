using System.Globalization;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal sealed record AiSavedIncidentQuery(int Limit, bool Compare, string Resource, DateOnly? Day);

internal static partial class AiSavedIncidents
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Resource = @"cpu temperature|gpu temperature|cpu|gpu|memory|network|(?:(?:primary|secondary) )?disk(?: latency| activity)?";
    internal const string AnswerGuidance =
        "Use only the saved incident results below. State the recorded selection times and trigger readings. " +
        "For a comparison, describe the change from the older recording to the newer one and the observed sample counts. " +
        "Keep unavailable readings explicit. Treat these as recorded snapshots, not current readings or proof of causation.";

    internal static bool Matches(string question) => IncidentQuestion().IsMatch(question);

    internal static AiQuestionRange? Resolve(string prompt, DateTimeOffset now, TimeZoneInfo zone)
    {
        var clauses = AiDataIntent.Split(prompt).Where(Matches).ToArray();
        if (clauses.Length != 1) return null;
        var question = clauses[0].Trim();
        if (LatestTrigger().IsMatch(question)) return new(SavedIncidents: new(1, false, "", null));
        var match = Query().Match(question);
        if (!match.Success) return null;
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

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var date = match.Groups["day"].Value.ToLowerInvariant();
        DateOnly? day = date switch
        {
            "" => null,
            "today" => today,
            "yesterday" => today.AddDays(-1),
            _ when DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var parsed) && parsed <= today => parsed,
            _ => null
        };
        if (date.Length > 0 && day is null) return null;
        return new(SavedIncidents: new(limit, compare, match.Groups["resource"].Value.ToLowerInvariant(), day));
    }

    internal static (string Text, bool HasData) Read(string folder, AiSavedIncidentQuery query, TimeZoneInfo zone,
        CancellationToken token)
    {
        FlightRecorderWindow.SavedIncidentRow[] files;
        try
        {
            files = FlightRecorderWindow.ListSavedIncidents(folder, token);
        }
        catch (Exception error) when (FlightRecorderWindow.IsSavedIncidentReadError(error))
        {
            return (Strings.SavedIncidentsFolderUnavailable, false);
        }
        if (files.Length == 0) return (Strings.SavedIncidentsEmpty, false);

        var matches = new List<Match>();
        var unreadable = 0;
        foreach (var file in files)
        {
            IncidentRecording recording;
            try
            {
                recording = IncidentRecording.Load(file.Path, token);
            }
            catch (Exception error) when (FlightRecorderWindow.IsSavedIncidentReadError(error))
            {
                unreadable++;
                continue;
            }
            if (recording.SelectedIndex < 0) continue;
            var selected = recording.Observations[recording.SelectedIndex].Sample;
            var at = TimeZoneInfo.ConvertTime(selected.Timestamp, zone);
            if (query.Day is { } day && DateOnly.FromDateTime(at.DateTime) != day ||
                !MatchesResource(query.Resource, recording.Trigger?.Metric ?? recording.Metric) ||
                matches.Count == query.Limit && at < matches[^1].At) continue;

            var trigger = recording.Trigger;
            var metric = trigger?.Metric ?? recording.Metric;
            // Use the generic metric labels. Paths, device names, probe targets and process names stay local.
            var label = CaptureReportText.MetricName(metric, new ResourceSample());
            if (trigger is not null) label += $" · {CaptureReportText.Value(metric, trigger.Value)}";
            var summary = query.Compare ? IncidentTimeline.SummarizeResource(recording, recording.Metric) : null;
            matches.Add(new(at, label, recording.Metric, summary));
            matches = matches.OrderByDescending(item => item.At).Take(query.Limit).ToList();
        }

        var incomplete = unreadable > 0 ? "\n" + Strings.Format(Strings.AiIncidentUnreadable, unreadable) : "";
        if (matches.Count == 0) return (Strings.AiIncidentNone + incomplete, false);
        if (query.Compare && matches.Count < 2) return (Strings.AiIncidentNeedTwo + incomplete, false);
        if (query.Compare && matches[0].Metric != matches[1].Metric)
            return (Strings.AiIncidentDifferentMetrics + incomplete, false);

        var lines = new List<string> { Strings.SavedIncidents };
        if (query.Compare)
        {
            var metric = matches[0].Metric;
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
        return (string.Join("\n", lines) + incomplete, true);
    }

    private static string Describe(Match match) => $"{Stamp(match.At)} · {match.Trigger}";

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

    private static bool MatchesResource(string resource, CaptureMetric metric) => resource switch
    {
        "" => true,
        "cpu" => metric == CaptureMetric.Cpu,
        "cpu temperature" => metric == CaptureMetric.CpuTemperature,
        "gpu" => metric == CaptureMetric.Gpu,
        "gpu temperature" => metric == CaptureMetric.GpuTemperature,
        "memory" => metric is CaptureMetric.Memory or CaptureMetric.CommitUtilizationPercent or CaptureMetric.PagingReadsPerSecond,
        "network" => metric is CaptureMetric.Network or CaptureMetric.NetworkProbeLatency or CaptureMetric.NetworkProbeTimeout,
        "disk" => metric is CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk || CaptureRules.IsDiskLatency(metric),
        "disk latency" => CaptureRules.IsDiskLatency(metric),
        "disk activity" => metric is CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk,
        "primary disk" => metric is CaptureMetric.PrimaryDisk or CaptureMetric.PrimaryDiskLatency,
        "secondary disk" => metric is CaptureMetric.SecondaryDisk or CaptureMetric.SecondaryDiskLatency,
        "primary disk latency" => metric == CaptureMetric.PrimaryDiskLatency,
        "secondary disk latency" => metric == CaptureMetric.SecondaryDiskLatency,
        "primary disk activity" => metric == CaptureMetric.PrimaryDisk,
        "secondary disk activity" => metric == CaptureMetric.SecondaryDisk,
        _ => false
    };

    private sealed record Match(DateTimeOffset At, string Trigger, CaptureMetric Metric, IncidentTimeline.ResourceSummary? Summary);

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?:find|search(?:\s+for)?|list|show(?:\s+me)?|compare|what triggered)\s+" +
        @"(?:(?:my|the)\s+)?(?:(?:latest|last|most recent)\s+)?(?:(?:\d+|one|two|three|four|five)\s+)?" +
        @"(?:saved\s+)?(?:(?:" + Resource + @")\s+)?(?:incidents?|captures?)\b)", Options)]
    private static partial Regex IncidentQuestion();

    [GeneratedRegex(@"^\s*(?:please\s+)?what triggered (?:my |the )?(?:latest|last|most recent) (?:saved )?(?:incident|capture)[?.!]?\s*$", Options)]
    private static partial Regex LatestTrigger();

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:(?<compare>compare)|find|search(?:\s+for)?|list|show(?:\s+me)?)\s+" +
        @"(?:(?:my|the)\s+)?(?:(?<latest>latest|last|most recent)\s+)?(?:(?<count>[1-5]|one|two|three|four|five)\s+)?" +
        @"(?:saved\s+)?(?:(?<resource>" + Resource + @")\s+)?(?:incidents?|captures?)" +
        @"(?:\s+(?:(?:on|from)\s+)?(?<day>today|yesterday|\d{4}-\d{2}-\d{2}))?\s*[?.!]?\s*$", Options)]
    private static partial Regex Query();
}
