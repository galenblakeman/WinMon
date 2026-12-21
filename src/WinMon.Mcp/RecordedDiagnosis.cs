using System.Text.Json;
using ModelContextProtocol.Protocol;
using MonCore.Headless;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private static readonly TimeSpan DiagnosisWindow = TimeSpan.FromSeconds(15);

    private readonly Func<DateTimeOffset, DateTimeOffset, CancellationToken, IncidentEventResult> _readDiagnosisEvents =
        readDiagnosisEvents ?? new WindowsHistoryEventReader().Read;

    private static readonly (ResourceTrendMetric Metric, string Name, double? Threshold)[] DiagnosisTrendMetrics =
    [
        (ResourceTrendMetric.Cpu, "cpu", 85),
        (ResourceTrendMetric.MemoryPercent, "physicalMemoryUsed", 90),
        (ResourceTrendMetric.PrimaryDiskLatency, "diskLatency", 50),
        (ResourceTrendMetric.Gpu, "gpuEngine", 95),
        (ResourceTrendMetric.CommitUtilizationPercent, SystemDiagnosis.CommitMetric,
            SystemDiagnosis.CommitTriageThreshold),
        (ResourceTrendMetric.PagingReadsPerSecond, SystemDiagnosis.PagingMetric, null)
    ];

    private async Task<CallToolResult> DiagnoseRecordedAsync(string symptom, DateTimeOffset incident,
        string application,
        bool includeNames, string? captureFolder, CancellationToken token)
    {
        var diagnosis = await ReadIncidentContextAsync(symptom, incident, application, captureFolder, token);
        return RecordedDiagnosisResult(diagnosis, includeNames);
    }

    private Task<CallToolResult> DiagnoseIncidentFileAsync(string symptom, string path, DateTimeOffset? incident,
        string application, bool includeNames, CancellationToken token)
    {
        return RunIncidentRead(readToken =>
        {
            const string source = "explicitIncident";
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return Historical("unavailable");
            var recording = IncidentRecording.Load(path, readToken);
            readToken.ThrowIfCancellationRequested();

            if (recording.SelectedIndex < 0) return Historical("notObserved");
            var center = incident ?? recording.Observations[recording.SelectedIndex].Sample.Timestamp.ToUniversalTime();
            var (matches, range) = FindWallTimeRange(recording.Observations, center,
                incident is null ? recording.SelectedIndex : null);
            if (center < DateTimeOffset.MinValue + DiagnosisWindow ||
                center > DateTimeOffset.MaxValue - DiagnosisWindow)
                return Historical("notObserved");
            var start = center - DiagnosisWindow;
            var end = center + DiagnosisWindow;
            var samples = matches == 1 ? IncidentSamples(recording, range, start, end) : [];
            var diagnosis = SystemDiagnosis.Analyze(symptom, start, end, samples, source, true);
            if (matches != 1)
                diagnosis = diagnosis with
                {
                    Coverage = [new(source, matches > 1 ? "ambiguous" : "notObserved", 0, 0)]
                };
            else
                diagnosis = AddEventContext(diagnosis, recording.WindowsEvents, "savedIncidentEvents", application);
            return RecordedDiagnosisResult(diagnosis, includeNames);
        }, token);
    }

    private CallToolResult RecordedDiagnosisResult(SystemDiagnosis diagnosis, bool includeNames)
    {
        return Historical(DiagnosisStatus(diagnosis), diagnosis.ForSharing(includeNames),
            diagnosis.Measurements.Length + diagnosis.Events.Length);
    }

    private async Task<SystemDiagnosis> ReadIncidentContextAsync(string symptom, DateTimeOffset incident,
        string application,
        string? captureFolder, CancellationToken token)
    {
        var start = incident - DiagnosisWindow;
        var end = incident + DiagnosisWindow;
        var frames = owner.ReadAfter(0).Select(frame => frame.Frame.Full)
            .Where(sample => sample.Timestamp >= start && sample.Timestamp <= end).ToArray();
        var diagnosis = SystemDiagnosis.Analyze(symptom, start, end, frames, "mcpSessionHistory", true);
        var userData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var winMonFolder = diagnosisDataDirectory ?? (userData.Length == 0 ? "" : Path.Combine(userData, "WinMon"));
        var lookup = await Task.Run(() => FindIncident(captureFolder ?? Path.Combine(winMonFolder, "Captures"),
            incident, token,
            captureFolder is null ? "defaultCaptureLookup" : "explicitCaptureLookup"), token);
        var coverage = diagnosis.Coverage;
        if (lookup.Recording is { } recording)
        {
            var samples = IncidentSamples(recording, lookup.ObservationRange, start, end);
            var saved = SystemDiagnosis.Analyze(symptom, start, end, samples, "desktopIncident", true);
            coverage = [.. coverage, .. saved.Coverage];
            diagnosis = diagnosis.WithRecordedMeasurements(saved);
        }

        diagnosis = diagnosis with { Coverage = [.. coverage, lookup.Coverage] };
        var useAllTrendMetrics = diagnosis.Verdict is "insufficientEvidence" or "resourceContextOnly";
        if (IsLocalDiagnosticPath(winMonFolder) &&
            (useAllTrendMetrics ||
             diagnosis.Measurements.Any(row => IsHistoricalMemoryMetric(row.Metric) && !row.Peak.HasValue)))
            diagnosis = await AddArchivedTrendsAsync(diagnosis, Path.Combine(winMonFolder, "resource-trends.json.gz"),
                useAllTrendMetrics, token);

        // Fall back to the independent machine archive only for still-missing measurements.
        // Do not add desktop and background coverage for overlapping minutes.
        if (diagnosis.Measurements.Any(row => !row.Peak.HasValue) && IsLocalDiagnosticPath(BackgroundTrendsPath()))
            diagnosis = await AddArchivedTrendsAsync(diagnosis, BackgroundTrendsPath(),
                useAllTrendMetrics, token, "backgroundTrendMinutes");

        if (lookup.Recording is { } matched)
        {
            var savedEvents = matched.WindowsEvents;
            diagnosis = AddEventContext(diagnosis, savedEvents, "savedIncidentEvents", application);
            if (!savedEvents.LimitReached &&
                savedEvents.Coverage.All(row => row.Status == IncidentEventCoverageStatus.Complete))
                return diagnosis;
        }

        return await AddWindowsContextAsync(diagnosis, application, token);
    }

    private static MonitorSample[] IncidentSamples(IncidentRecording recording, Range range, DateTimeOffset start,
        DateTimeOffset end)
    {
        return recording.Observations[range].Select(row => row.Sample)
            .Where(sample => sample.Timestamp >= start && sample.Timestamp <= end).ToArray();
    }

    internal static (IncidentRecording? Recording, DiagnosisSource Coverage, Range ObservationRange) FindIncident(
        string folder, DateTimeOffset incident, CancellationToken token, string source = "defaultCaptureLookup")
    {
        const int fileLimit = 256;
        const int readLimit = 4;
        if (!IsLocalDiagnosticPath(folder)) return (null, new(source, "unavailable", 0, 0), default);
        try
        {
            var directory = new DirectoryInfo(folder);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                return (null, new(source, "unavailable", 0, 0), default);
            var candidates = directory.EnumerateFiles("*" + IncidentExtension,
                    new EnumerationOptions
                        { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })
                .Where(file =>
                {
                    token.ThrowIfCancellationRequested();
                    return file.Extension.Equals(IncidentExtension, StringComparison.OrdinalIgnoreCase);
                }).Take(fileLimit + 1).ToArray();
            var reads = 0;
            var unreadable = 0;
            IncidentRecording? best = null;
            Range bestRange = default;
            var bestDistance = TimeSpan.MaxValue;
            var foundAmbiguous = false;
            foreach (var candidate in candidates.Take(fileLimit)
                         .OrderBy(file => (new DateTimeOffset(file.LastWriteTimeUtc) - incident).Duration())
                         .ThenBy(file => file.Name, StringComparer.Ordinal).Take(readLimit))
            {
                token.ThrowIfCancellationRequested();
                reads++;
                IncidentRecording recording;
                try
                {
                    recording = IncidentRecording.Load(candidate.FullName, token);
                }
                catch (Exception ex) when (IsArchiveFailure(ex))
                {
                    unreadable++;
                    continue;
                }

                var (matches, range) = FindWallTimeRange(recording.Observations, incident);
                if (matches > 1) foundAmbiguous = true;
                if (matches != 1) continue;
                var distance = (recording.Observations[recording.SelectedIndex].Sample.Timestamp - incident).Duration();
                if (distance >= bestDistance) continue;
                best = recording;
                bestRange = range;
                bestDistance = distance;
            }

            token.ThrowIfCancellationRequested();
            var status = best is not null ? "matched"
                : foundAmbiguous ? "ambiguous"
                : candidates.Length > readLimit || unreadable > 0 ? "partial" : "notObserved";
            return (best, new(source, status, reads, unreadable), bestRange);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            return (null, new(source, "notObserved", 0, 0), default);
        }
        catch (Exception ex) when (IsArchiveFailure(ex))
        {
            return (null, new(source, "unavailable", 0, 0), default);
        }
    }

    private static (int Matches, Range ObservationRange) FindWallTimeRange(
        IncidentObservation[] observations, DateTimeOffset incident, int? selectedIndex = null)
    {
        if (observations.Length == 0) return default;
        var start = 0;
        var matches = 0;
        Range range = default;
        // A backward clock change starts another pass through local wall time.
        for (var end = 1; end <= observations.Length; end++)
        {
            var last = observations[end - 1].Sample.Timestamp;
            if (end < observations.Length && observations[end].Sample.Timestamp > last) continue;
            if (selectedIndex is { } selected
                    ? selected >= start && selected < end
                    : incident >= observations[start].Sample.Timestamp && incident <= last)
            {
                matches++;
                range = start..end;
            }

            start = end;
        }

        return (matches, range);
    }

    private static bool IsHistoricalMemoryMetric(string metric)
    {
        return metric is SystemDiagnosis.CommitMetric or SystemDiagnosis.PagingMetric;
    }

    private static async Task<SystemDiagnosis> AddArchivedTrendsAsync(SystemDiagnosis diagnosis, string path,
        bool useAllTrendMetrics, CancellationToken token, string source = "desktopTrendMinutes")
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return diagnosis with { Coverage = [.. diagnosis.Coverage, new(source, "unavailable", 0, 0)] };
            var archive = await ResourceTrendArchive.LoadAsync(path, token);
            var minutes = archive.GetBuckets(diagnosis.EndUtc, diagnosis.EndUtc - diagnosis.StartUtc);
            var measurements = ProjectArchivedTrendMeasurements(diagnosis, minutes, useAllTrendMetrics, source);

            if (measurements.Count == 0)
                return diagnosis with
                {
                    Coverage = [.. diagnosis.Coverage, new(source, "notObserved", minutes.Count, 0)]
                };
            var coverage = new DiagnosisSource(source, "minuteAggregatesOnly", minutes.Count, 0);
            if (!useAllTrendMetrics)
            {
                var byMetric = measurements.ToDictionary(row => row.Metric);
                return diagnosis with
                {
                    Summary = diagnosis.Verdict == "noPressureObserved"
                        ? "Available detailed readings stayed below triage thresholds. Archive minute peaks may fall outside the requested window."
                        : diagnosis.Summary + " Archive minute peaks may fall outside the requested window.",
                    Coverage = [.. diagnosis.Coverage, coverage],
                    Measurements = diagnosis.Measurements.Select(row => byMetric.GetValueOrDefault(row.Metric, row))
                        .ToArray()
                };
            }

            return diagnosis with
            {
                Verdict = "aggregateContextOnly",
                Summary =
                "Archive minute aggregates overlap the incident window. A minute peak may have occurred outside the requested window. Process attribution is unavailable.",
                NextCheck = measurements.Any(row =>
                    row.Metric == SystemDiagnosis.CommitMetric && row.ElevatedObservations > 0)
                    ? SystemDiagnosis.Next(SystemDiagnosis.CommitMetric)
                    : diagnosis.NextCheck,
                Coverage = [.. diagnosis.Coverage, coverage],
                Measurements = [.. measurements, .. diagnosis.Measurements.Where(row => row.Peak.HasValue)]
            };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return diagnosis with { Coverage = [.. diagnosis.Coverage, new(source, "notObserved", 0, 0)] };
        }
        catch (Exception ex) when (IsArchiveFailure(ex))
        {
            return diagnosis with { Coverage = [.. diagnosis.Coverage, new(source, "unavailable", 0, 0)] };
        }
    }

    private static List<DiagnosisMeasurement> ProjectArchivedTrendMeasurements(SystemDiagnosis diagnosis,
        IReadOnlyList<ResourceTrendBucket> minutes, bool useAllTrendMetrics, string source)
    {
        var observed = diagnosis.Measurements.Where(row => row.Peak.HasValue).Select(row => row.Metric).ToHashSet();
        var measurements = new List<DiagnosisMeasurement>();
        foreach (var (metric, name, threshold) in DiagnosisTrendMetrics)
        {
            if (observed.Contains(name) || (!useAllTrendMetrics && !IsHistoricalMemoryMetric(name))) continue;
            var points = minutes.Where(bucket =>
                    bucket.Values.TryGetValue(metric, out var point) && point.Average.HasValue)
                .Select(bucket => bucket.Values[metric]).OrderByDescending(point => point.Maximum).ToArray();
            if (points.Length == 0) continue;
            var peak = points[0];
            measurements.Add(new(source, name, TrendUnit(metric), peak.Maximum,
                peak.PeakUtcTicks is { } ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null, points.Length,
                threshold is { } limit ? points.Count(point => point.Maximum >= limit) : null, threshold, null,
                points.Sum(point => point.ObservedSeconds), SystemDiagnosis.DiagnosisLabel(peak.DeviceLabel)));
        }

        return measurements;
    }

    private async Task<SystemDiagnosis> AddWindowsContextAsync(SystemDiagnosis diagnosis, string application,
        CancellationToken token)
    {
        var result = await Task.Run(() => _readDiagnosisEvents(diagnosis.StartUtc, diagnosis.EndUtc, token), token);
        token.ThrowIfCancellationRequested();
        return AddEventContext(diagnosis, result, "windowsEvents", application);
    }

    internal static SystemDiagnosis AddEventContext(SystemDiagnosis diagnosis, IncidentEventResult result,
        string source, string application)
    {
        var center = diagnosis.StartUtc + (diagnosis.EndUtc - diagnosis.StartUtc) / 2;
        var nearby = result.Events
            .Where(item => item.Timestamp >= diagnosis.StartUtc && item.Timestamp <= diagnosis.EndUtc)
            .Where(item => application.Length == 0 || item.CrashSignature is null ||
                           item.CrashSignature.Application.Contains(application, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var projected = nearby.Select(item => new DiagnosisEvent(source, item.Timestamp.ToUniversalTime(),
                SystemDiagnosis.DiagnosisLabel(item.Provider), item.EventId, item.Level.ToString(),
                item.CrashSignature is { } signature ? SystemDiagnosis.DiagnosisLabel(signature.Application) : null))
            .ToArray();
        var events = diagnosis.Events.Concat(projected)
            .DistinctBy(EventKey)
            .OrderBy(item => (item.Utc - center).Duration()).Take(12).OrderBy(item => item.Utc).ToArray();
        var shown = events.Select(EventKey).ToHashSet();
        var coverage = result.Coverage.Select(row => new DiagnosisSource(source + "/" + row.Log,
            row.Status.ToString(), 0, 0));
        return diagnosis with
        {
            Verdict = diagnosis.Verdict == "insufficientEvidence" && events.Length > 0
                ? "eventContextOnly"
                : diagnosis.Verdict,
            Summary = diagnosis.Verdict == "insufficientEvidence" && events.Length > 0
                ? "Windows events provide timing context. Resource readings are unavailable and events alone do not establish the cause."
                : diagnosis.Summary,
            Events = events,
            Coverage =
            [
                .. diagnosis.Coverage, .. coverage, new(source,
                    result.LimitReached || !shown.IsSupersetOf(projected.Select(EventKey)) ? "limited" : "queried",
                    nearby.Length, 0)
            ]
        };

        static (DateTimeOffset, string, int, string, string?) EventKey(DiagnosisEvent item)
        {
            return (item.Utc, item.Provider, item.EventId, item.Level, item.Application);
        }
    }

    private async Task<CallToolResult> DiagnoseRecurrenceAsync(string symptom, DateTimeOffset now, string application,
        bool includeNames,
        CancellationToken token)
    {
        var start = now.AddDays(-30);
        var result = await _crashProvider.ReadAsync(new HistoricalEvidenceRequest(start, now), token);
        token.ThrowIfCancellationRequested();
        var groups = CrashGroups.Build(result.Events).Where(group =>
            (symptom != "freeze" || group.Key.Kind == CrashKind.Hang) &&
            group.Key.Application.Contains(application, StringComparison.OrdinalIgnoreCase)).Take(11).ToArray();
        var lead = groups.FirstOrDefault();
        var diagnosis = lead is null
            ? SystemDiagnosis.Analyze(symptom, start, now, [], "resourceContext")
            : await ReadIncidentContextAsync(symptom, lead.LastTime.ToUniversalTime(), application, null, token);
        var failureCoverage = new CrashCoverageObservation(result.ApplicationCoverage.Status.ToString(),
            result.LimitReached,
            result.OldestRetainedApplicationEvent?.ToUniversalTime());
        diagnosis = diagnosis with
        {
            FailureWindowStartUtc = start, FailureWindowEndUtc = now,
            Verdict = lead is { Count: > 1 } ? "recurringFailureObserved" :
            lead is not null ? "failureObserved" : "insufficientEvidence",
            Summary = lead is { Count: > 1 }
                ? "The retained Windows log contains a recurring failure signature. Nearby resource and event readings provide timing context."
                : lead is not null
                    ? "The retained Windows log contains an application failure with this signature."
                    : "No matching structured failure was observed in the available Windows Application log.",
            NextCheck = lead?.Key.Kind == CrashKind.Hang
                ? "If the hang recurs, capture a Windows Performance Recorder trace and inspect the application's thread waits in Windows Performance Analyzer."
                : lead is not null
                    ? "Check the application and faulting module versions with the app vendor. Collect a crash dump if the vendor needs stack evidence."
                    : "Check the app name and the reported event-log coverage. If it happens again, note the time and rerun diagnosis.",
            Failures = groups.Take(10).Select(group =>
            {
                var entry = CrashGroupObservation.From(group);
                return new DiagnosisFailure(entry.Kind, entry.Application, entry.Module, entry.ExceptionCode,
                    entry.Offset,
                    entry.Count, entry.FirstUtc, entry.LastUtc, entry.Versions.Take(5).ToArray());
            }).ToArray(),
            CrashCoverage = failureCoverage
        };
        return Historical(DiagnosisStatus(diagnosis), diagnosis.ForSharing(includeNames), diagnosis.Failures.Length,
            groups.Length > 10);
    }

    private static bool IsArchiveFailure(Exception ex)
    {
        return ex is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or ArgumentException or OverflowException;
    }
}
