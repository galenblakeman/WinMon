using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal sealed record AiSavedIncidentEvidence(IncidentTimeline.Comparison Comparison,
    IncidentEventResult Events, IncidentDiskTrace? DiskTrace)
{
    internal string Format(DateTimeOffset center, CaptureMetric metric)
    {
        var lines = new List<string>
        {
            Strings.SavedIncidents,
            Strings.FlightRecorderCompare,
            Strings.FlightRecorderComparisonCaption,
            CaptureReportText.MetricName(metric, new ResourceSample()) + " · " +
                Periods(Comparison.Before, Comparison.During, Comparison.After,
                    value => CaptureReportText.Value(metric, value))
        };
        foreach (var row in Comparison.Processes.Take(5))
        {
            string ProcessValue(double value) => metric switch
            {
                CaptureMetric.Memory => UsageText.Bytes(value),
                CaptureMetric.Network or CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk or
                    CaptureMetric.PrimaryDiskLatency or CaptureMetric.SecondaryDiskLatency => UsageText.Bytes(value) + "/s",
                _ => Strings.Format(Strings.PercentOneDecimal, value)
            };
            lines.Add($"{AiSkillData.PublicName(row.Process.Name)} · {Periods(row.Before, row.During, row.After, ProcessValue)}");
        }

        var start = center.AddSeconds(-15);
        var end = center.AddSeconds(15);
        lines.Add(Strings.FlightRecorderEvents);
        lines.Add(Strings.Format(Strings.AiHistoryWindow, AiSkillData.Timestamp(start), AiSkillData.Timestamp(end)));
        lines.Add(FlightRecorderWindow.FormatEventCoverage(Events.Coverage.Count == 0
            ? Events with { Coverage = IncidentEventResult.Unknown.Coverage } : Events, pending: false));
        var nearby = Events.Events.Where(item => item.Timestamp >= start && item.Timestamp < end)
            .OrderBy(item => (item.Timestamp - center).Duration()).ToArray();
        if (nearby.Length == 0 && !Events.LimitReached &&
            Events.Coverage.Count > 0 && Events.Coverage.All(log => log.Status == IncidentEventCoverageStatus.Complete))
            lines.Add(Strings.FlightRecorderEventNoEvents);
        if (nearby.Length > 5)
            lines.Add(Strings.Format(Strings.ActivityTopCountFormat, 5));
        foreach (var item in nearby.Take(5).OrderBy(item => item.Timestamp))
        {
            var failure = item.CrashSignature is { } signature && CrashSignatures.IsValid(signature)
                ? string.Join(" · ", new[] { signature.Application, signature.Module,
                    signature.ExceptionCode is { } code ? $"0x{code:X8}" : null }.OfType<string>())
                : null;
            var provider = item.Provider.IndexOfAny(['/', '\\', ':']) < 0
                ? AiSkillData.PublicName(item.Provider) : Strings.Unknown;
            lines.Add($"{AiSkillData.Timestamp(item.Timestamp)} · {FlightRecorderWindow.EventLevel(item.Level)} · " +
                      $"{provider} ({item.EventId})" + (failure is null ? "" : $" · {failure}"));
        }

        if (DiskTrace is { } trace && (trace.StartUtc is null || trace.EndUtc >= start && trace.StartUtc < end))
            AddTrace(lines, trace);
        return string.Join("\n", lines);
    }

    private static string Periods(IncidentTimeline.Reading before, IncidentTimeline.Reading during,
        IncidentTimeline.Reading after, Func<double, string> format)
    {
        string Show(IncidentTimeline.Reading reading) => reading.Average is { } value
            ? Strings.Format(Strings.FlightRecorderObservedMean, format(value), reading.Observations)
            : Strings.Unavailable;
        return $"{Strings.FlightRecorderBefore} {Show(before)} · {Strings.FlightRecorderDuring} {Show(during)} · " +
               $"{Strings.FlightRecorderAfter} {Show(after)}";
    }

    private static void AddTrace(List<string> lines, IncidentDiskTrace trace)
    {
        lines.Add(Strings.DiskTraceTab);
        if (trace.Status is not (IncidentDiskTraceStatus.Recorded or IncidentDiskTraceStatus.Shortened))
        {
            lines.Add(Strings.Format(trace.Status switch
            {
                IncidentDiskTraceStatus.RequiresAdministrator => Strings.DiskTraceRequiresAdministrator,
                IncidentDiskTraceStatus.VolumeUnavailable => Strings.DiskTraceVolumeUnavailable,
                IncidentDiskTraceStatus.Busy => Strings.DiskTraceBusy,
                _ => Strings.DiskTraceUnavailable
            }, trace.Volume));
            return;
        }
        lines.Add(Strings.Format(Strings.DiskTraceSummary, trace.Volume, trace.StartUtc?.ToLocalTime(),
            trace.EndUtc?.ToLocalTime(), trace.Processes.Sum(row => row.Operations), trace.ObservedOperations));
        lines.Add(Strings.Format(Strings.DiskTraceCoverage,
            UsageText.Bytes(trace.Processes.Sum(row => row.ReadBytes + row.WriteBytes)),
            UsageText.Bytes(trace.ObservedBytes), trace.BoundaryOperations, trace.EventsLost));
        if (trace.Status == IncidentDiskTraceStatus.Shortened || trace.LimitsReached || trace.EventsLost > 0)
            lines.Add(Strings.DiskTracePartial);
        if (trace.Processes.Length > 5)
            lines.Add(Strings.Format(Strings.ActivityTopCountFormat, 5));
        foreach (var row in trace.Processes.OrderByDescending(row => row.ReadBytes + row.WriteBytes).Take(5))
            lines.Add($"{AiSkillData.PublicName(row.Name)} · {Strings.DiskTraceOperations} {row.Operations} · " +
                      $"{Strings.DiskTraceRead} {UsageText.Bytes(row.ReadBytes)} · " +
                      $"{Strings.DiskTraceWrite} {UsageText.Bytes(row.WriteBytes)}");
    }
}
