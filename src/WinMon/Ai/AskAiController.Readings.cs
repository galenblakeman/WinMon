using System.Diagnostics;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Monitoring;
using WinMon.Resources;

namespace WinMon.Ai;

internal sealed partial class AskAiController
{
    /// <summary>Replacement readers that tests supply to Ask AI.</summary>
    private sealed record AiReadingOverrides(
        Func<MonitorSample?>? LiveSample,
        Func<CancellationToken, Task<HardwareInventorySnapshot>>? Hardware,
        Func<CancellationToken, Task<ResourceTrendArchive>>? BackgroundTrends,
        Func<DateTimeOffset, DateTimeOffset, CancellationToken, CrashEventResult>? Crashes,
        Func<CancellationToken, IReadOnlyList<AiDiskCapacity.Volume>>? DiskCapacity,
        AiDesktopContext? DesktopContext);

    /// <summary>Collects the WinMon readings for one Ask AI question, with the labels and charts that go with them.</summary>
    private sealed class AiReadings(MainWindow window, AiRequestBudget operation, AiDataSources offered, string question,
        AiSpikeSelection? spike, AiReadingOverrides overrides)
    {
        private static readonly IReadOnlyDictionary<AiDataSources, Func<string>> RangePrompts =
            new Dictionary<AiDataSources, Func<string>>
            {
                [AiDataSources.History] = () => Strings.AiClarifyHistoryRange,
                [AiDataSources.DetailedHistory] = () => Strings.AiClarifyHistoryRange,
                [AiDataSources.ProcessHistory] = () => Strings.AiProcessHistoryRange,
                [AiDataSources.SavedIncidents] = () => Strings.AiIncidentQuery,
                [AiDataSources.SystemHealth] = () => Strings.AiClarifyHistoryRange,
                [AiDataSources.DiskCapacity] = () => Strings.AiReadingsUnavailable,
                [AiDataSources.MemoryPressure] = () => Strings.AiReadingsUnavailable,
                [AiDataSources.GpuMemory] = () => Strings.AiReadingsUnavailable,
                [AiDataSources.AppCrashes] = () => Strings.AiClarifyCrashRange,
                [AiDataSources.SystemEvents] = () => Strings.AiClarifySystemEventsRange,
                [AiDataSources.AppUsage] = () => Strings.AiClarifyUsageRange,
                [AiDataSources.Both] = () => Strings.AiClarifyUsageRange,
                [AiDataSources.NetworkReliability] = () => Strings.AiClarifyReliabilityRange,
                [AiDataSources.Slowdown] = () => Strings.AiClarifySlowdownRange,
                [AiDataSources.ServiceUsage] = () => Strings.ServicesUnavailable
            };

        private static readonly IReadOnlyDictionary<AiDataSources, Func<string>> UnavailableMessages =
            new Dictionary<AiDataSources, Func<string>>
            {
                [AiDataSources.AppUsage] = () => Strings.AiUsageUnavailable,
                [AiDataSources.HardwareInfo] = () => $"{Strings.MenuHardwareInfo}: {Strings.Unavailable}",
                [AiDataSources.AppCrashes] = () => Strings.AiCrashUnavailable,
                [AiDataSources.SystemEvents] = () => Strings.AiSystemEventsUnavailable,
                [AiDataSources.SystemHealth] = () => Strings.AiSystemHealthUnavailable,
                [AiDataSources.DiskCapacity] = () => Strings.AiDiskCapacityUnavailable,
                [AiDataSources.AppPorts] = () => Strings.ConnectionsUnavailable,
                [AiDataSources.PortOwner] = () => Strings.ConnectionsUnavailable,
                [AiDataSources.ServiceUsage] = () => Strings.ServicesUnavailable,
                [AiDataSources.NetworkReliability] = () => Strings.AiNetworkReliabilityUnavailable,
                [AiDataSources.Slowdown] = () => Strings.AiHistoryNoReadings
            };

        private string _networkStatus = Strings.NetworkProcessMonitoringUnavailable;
        private string _historyStatus = Strings.AiHistoryNoReadings;
        private string _incidentStatus = Strings.AiIncidentNone;
        private string _processStatus = Strings.AiReadingsUnavailable;
        private Task<IReadOnlyList<MonitorSample>>? _backgroundSamples;
        private Task<ResourceTrendArchive>? _backgroundTrends;

        internal List<AiSnapshotLabel> SnapshotLabels { get; } = [];
        internal Dictionary<string, AiReplyChart> ChartOffers { get; } = new(StringComparer.Ordinal);
        internal bool RequestedChartData { get; private set; }
        internal AiIncidentPair? IncidentMetricChoice { get; private set; }
        internal AiLead? Lead { get; private set; }
        /// <summary>The latest port owner the model looked up, kept so a follow-up can ask about that process.</summary>
        internal AiPortOwnerReference? PortOwner { get; private set; }

        internal async Task<(string? Text, string Unavailable, AiPortOwnerReference? Owner)> ReadLocalAnswerAsync(
            AiQuestionIntent intent, AiMessage[] prior)
        {
            if (intent.PortLookup is { } lookup)
            {
                operation.Start();
                var result = await ReadLocalPortAsync(lookup);
                return (result?.Text, Strings.ConnectionsUnavailable, result?.Owner);
            }
            if (intent.PortProcessDetails || intent.Application is not null)
            {
                var sample = LiveSample();
                var now = DateTimeOffset.UtcNow;
                if (intent.Application is { } application)
                {
                    var (text, unavailable) = AiLiveProcessDetails.ReadApplication(application, sample, now);
                    return (text, unavailable, null);
                }
                var owner = prior.LastOrDefault()?.PortOwner;
                var (details, unavailableOwner) = AiLiveProcessDetails.ReadPortOwner(owner, sample, now);
                return (details, unavailableOwner, owner);
            }

            operation.Start();
            return (await ReadDiskCapacityAsync(), Strings.AiDiskCapacityUnavailable, null);
        }

        /// <summary>The current sample, or null when the last sampling attempt failed.</summary>
        private MonitorSample? LiveSample() => window._samplingError == SamplingError.ReadingsUnavailable
            ? null : overrides.LiveSample is null ? window.Session.LatestFull : overrides.LiveSample();

        private async Task<AiPortReadout?> ReadLocalPortAsync(AiPortLookup lookup)
        {
            var capture = window._samplingError == SamplingError.ReadingsUnavailable ? null : window.Session.Connections.Latest;
            if (lookup.NeedsOwnerRefresh(capture, DateTimeOffset.UtcNow))
            {
                var token = operation.Token;
                capture = await Task.Run(() => lookup.RefreshOwners(token), token).WaitAsync(token) ?? capture;
            }
            return lookup.Read(capture, DateTimeOffset.UtcNow);
        }

        internal async Task<(string Text, bool HasData)[]?> ReadResultsAsync(AiSkillRequest[] selections,
            bool modelPeriod = false)
        {
            var now = DateTimeOffset.UtcNow;
            var zone = TimeZoneInfo.Local;
            var ranges = selections.Select(selection => ResolveRange(selection, now, zone, modelPeriod)).ToArray();
            // An unclear period goes back to the user, or to a model that can correct it and still use the other readings.
            if (!modelPeriod && Array.FindIndex(ranges, range => range is null) is >= 0 and var unclear)
            {
                window.AskAi._aiStatus = RangePrompt(selections[unclear]);
                return null;
            }

            var results = new (string Text, bool HasData)[selections.Length];
            for (var index = 0; index < selections.Length; index++)
            {
                var selection = selections[index];
                if (ranges[index] is not { } range)
                {
                    results[index] = (RangePrompt(selection), false);
                    continue;
                }
                RequestedChartData |= selection.Sources == AiDataSources.AppCrashes ||
                    selection.Sources.HasFlag(AiDataSources.AppUsage) ||
                    selection.Sources == AiDataSources.History && SupportsHistoryChart(selection.Metric);
                var data = await ReadWinMonDataAsync(selection, range, now, zone);
                results[index] = (data ?? UnavailableReadings(selection, now), data is not null);
            }
            return results;
        }

        internal void OfferChart(AiReplyChart chart)
        {
            if (!chart.IsValid()) return;
            var id = chart.Id;
            for (var suffix = 2; ChartOffers.ContainsKey(id); suffix++) id = $"{chart.Id}-{suffix}";
            ChartOffers.Add(id, chart);
        }

        private void NoteLead(AiLead lead) => Lead = lead.Over(Lead);

        /// <summary>A read about one named app points the reply's buttons at it, as the live ranking does for its top app.</summary>
        private void NoteNamedProcess(string? application, int? processId, MonitorSample? sample)
        {
            var names = AiSkillData.MatchProcesses(application, processId, sample?.Processes ?? [])
                .Select(process => process.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (names is [var name]) NoteLead(new AiLead(null, CaptureMetric.ApplicationCpu, name));
        }

        private AiQuestionRange? ResolveRange(AiSkillRequest selection, DateTimeOffset now, TimeZoneInfo zone, bool modelPeriod) =>
            spike is not null ? new AiQuestionRange()
            : modelPeriod ? AiQuestionRange.ResolveModelRequest(selection, question, now, zone)
            : AiQuestionRange.Resolve(selection, question, now, zone);

        private static string RangePrompt(AiSkillRequest selection) =>
            RangePrompts.TryGetValue(selection.Sources, out var prompt) ? prompt() : Strings.AiClarifyNetworkRange;

        private string UnavailableReadings(AiSkillRequest selection, DateTimeOffset now)
        {
            if (selection is { Sources: AiDataSources.AppUsage, Period: AiUsagePeriod.Last12Hours } &&
                AiQuestionRange.RollingUsageMinutes(selection.Period) is { } minutes)
            {
                var end = RollingUsageArchive.CompletedMinuteEnd(now);
                return $"{AiSkillData.RecentUsageCoverage(end.AddMinutes(-minutes), end, 0)}\n\n{Strings.AiUsageUnavailable}";
            }
            return selection.Sources switch
            {
                AiDataSources.NetworkTraffic => _networkStatus,
                AiDataSources.History or AiDataSources.DetailedHistory => _historyStatus,
                AiDataSources.SavedIncidents => _incidentStatus,
                AiDataSources.ProcessDetails => _processStatus,
                _ => UnavailableMessages.TryGetValue(selection.Sources, out var message)
                    ? message() : Strings.AiReadingsUnavailable
            };
        }

        private async Task<string?> ReadWinMonDataAsync(AiSkillRequest selection, AiQuestionRange range,
            DateTimeOffset now, TimeZoneInfo zone)
        {
            operation.Token.ThrowIfCancellationRequested();
            if (window._preferences.DataMode == AiDataMode.Off || offered == AiDataSources.None) return null;
            if (selection.Sources == AiDataSources.SavedIncidents && range.SavedIncidents is { } query)
            {
                var folder = window._preferences.AutoCapture.Folder ?? window._preferenceStore.DefaultCaptureFolder;
                var token = operation.Token;
                var result = await Task.Run(() => AiSavedIncidents.Read(folder, query, zone, token), token);
                IncidentMetricChoice = result.MetricChoice;
                if (result.HasData) return RecordSnapshot(result.Text);
                _incidentStatus = result.Text;
                return null;
            }
            if (selection.Sources is AiDataSources.AppCrashes or AiDataSources.SystemEvents or AiDataSources.Slowdown or
                AiDataSources.NetworkReliability or AiDataSources.History or AiDataSources.DetailedHistory or AiDataSources.ProcessHistory)
                return await ReadRecordedDataAsync(selection, range, now, zone);
            return await ReadLiveDataAsync(selection, range, now);
        }

        private async Task<string?> ReadRecordedDataAsync(AiSkillRequest selection, AiQuestionRange range,
            DateTimeOffset now, TimeZoneInfo zone)
        {
            if (selection.Sources == AiDataSources.AppCrashes &&
                range.CrashStart is { } start && range.CrashEnd is { } end)
            {
                var crashes = await AiAppCrashes.ReadAsync(start, end, operation.Token, overrides.Crashes, selection.Application, OfferChart, NoteLead);
                if (crashes is not null)
                    SnapshotLabels.Add(new(Strings.AiAppCrashes, $"{AiSkillData.Timestamp(start)} – {AiSkillData.Timestamp(end)}"));
                return crashes;
            }
            if (selection.Sources == AiDataSources.SystemEvents && range.CrashStart is { } eventStart && range.CrashEnd is { } eventEnd)
                return RecordSnapshot(await AiSystemEvents.ReadAsync(eventStart, eventEnd, operation.Token));
            return selection.Sources switch
            {
                AiDataSources.Slowdown => await ReadSlowdownAsync(range, now, zone),
                AiDataSources.NetworkReliability => ReadNetworkReliability(range, now),
                AiDataSources.History => await ReadHistoryAsync(selection, range, now, zone),
                AiDataSources.DetailedHistory when range.HistoryStart is { } detailedStart &&
                    range.HistoryEnd is { } detailedEnd => ReadDetailedHistory(detailedStart, detailedEnd),
                AiDataSources.ProcessHistory when range.HistoryStart is { } first && range.HistoryEnd is { } last =>
                    RecordSnapshot(AiProcessHistory.Capture(selection, first, last, window.Session.History.Samples, NoteLead), history: true),
                _ => null
            };
        }

        private string? ReadDetailedHistory(DateTimeOffset start, DateTimeOffset end)
        {
            var result = AiDetailedHistory.Capture(window.Session.History.Samples, start, end, NoteLead);
            _historyStatus = result.Status;
            return RecordSnapshot(result.Context, history: true);
        }

        private async Task<string?> ReadLiveDataAsync(AiSkillRequest selection, AiQuestionRange range, DateTimeOffset now)
        {
            if (selection.Sources == AiDataSources.SamplePerformance)
                return RecordSnapshot(await SamplePerformanceAsync(selection), history: true);
            if (selection.Sources == AiDataSources.RecorderStatus)
                return RecordSnapshot(await ReadRecorderStatusAsync(now), history: true);
            if (selection.Sources == AiDataSources.HardwareInfo)
                return RecordSnapshot(await AiHardwareSkill.ReadAsync(operation.Token, overrides.Hardware));
            if (selection.Sources == AiDataSources.DiskCapacity)
                return RecordSnapshot(await ReadDiskCapacityAsync());
            if (selection.Sources == AiDataSources.DesktopContext)
                return RecordSnapshot(overrides.DesktopContext?.Format());
            if (selection.Sources == AiDataSources.StartupApps)
                return RecordSnapshot(await AiStartupApps.ReadAsync(window._startupCapture?.Snapshot, operation.Token,
                    window.StartupInventoryReaderForFixture, selection.Application));
            if (selection.Sources is AiDataSources.MemoryPressure or AiDataSources.GpuMemory)
            {
                var sample = LiveSample();
                return RecordSnapshot(AiMemoryReadings.Capture(selection.Sources, sample, DateTimeOffset.UtcNow, window._viewPaused));
            }
            if (selection.Sources == AiDataSources.ProcessSignature)
            {
                var sample = LiveSample();
                NoteNamedProcess(selection.Application, selection.ProcessId, sample);
                return RecordSnapshot(await AiProcessSignatures.ReadAsync(selection.Application, selection.ProcessId, sample,
                    DateTimeOffset.UtcNow, operation.Token));
            }
            if (selection.Sources == AiDataSources.CaptureRules)
                return RecordSnapshot(AiCaptureRules.Format(window._preferences.AutoCapture,
                    window.Session.Latest?.Resources ?? new ResourceSample()));
            if (selection.Sources == AiDataSources.PortOwner && selection.Port is { } port)
            {
                var readout = await ReadLocalPortAsync(new AiPortLookup(port, null));
                PortOwner = readout?.Owner ?? PortOwner;
                if (readout?.Owner is { } owner) NoteNamedProcess(null, owner.ProcessId, window.Session.LatestFull);
                return RecordSnapshot(readout?.Text);
            }
            if (selection.Sources == AiDataSources.ProcessDetails)
            {
                var sample = LiveSample();
                var (details, status) = selection.ProcessId is { } pid
                    ? AiLiveProcessDetails.ReadProcess(pid, sample, DateTimeOffset.UtcNow)
                    : AiLiveProcessDetails.ReadApplication(selection.Application ?? "", sample, DateTimeOffset.UtcNow);
                _processStatus = status;
                NoteNamedProcess(selection.Application, selection.ProcessId, sample);
                return RecordSnapshot(details);
            }
            if (selection.Sources == AiDataSources.AppPorts)
            {
                var sample = LiveSample();
                var token = operation.Token;
                var frame = await Task.Run(ReadConnections, token).WaitAsync(token);
                NoteNamedProcess(selection.Application, selection.ProcessId, sample);
                return RecordSnapshot(AiAppPorts.Read(selection.Application, selection.ProcessId, sample, frame, DateTimeOffset.UtcNow));
            }
            if (selection.Sources == AiDataSources.ServiceUsage)
                return RecordSnapshot(AiServiceUsage.Capture(window._samplingError is null ? window.Session.Services.Find(null) : null,
                    now, window._viewPaused, selection.Metric, selection.Application, selection.ServiceHostPid));
            if (selection.Sources == AiDataSources.NetworkTraffic && range.BackgroundTrafficHours is { } trafficHours)
            {
                var token = operation.Token;
                BackgroundAppTrafficResult? read = null;
                if (!window._diagnosticMode)
                {
                    try
                    {
                        read = await Task.Run(() => BackgroundAppTraffic.ReadAsync(trafficHours, now, token), token)
                            .WaitAsync(token);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
                var (context, status) = AiNetworkTraffic.Background(read, selection.Application, NoteLead);
                _networkStatus = status;
                return RecordSnapshot(context);
            }
            return selection.Sources switch
            {
                AiDataSources.SystemHealth => ReadSystemHealth(),
                AiDataSources.NetworkTraffic => ReadNetworkTraffic(selection, range, now),
                AiDataSources.CurrentReadings => ReadCurrentReadings(now),
                _ => ReadPerformanceAndUsage(selection, range, now)
            };
        }

        private string? ReadSystemHealth()
        {
            var sample = LiveSample();
            // The chart may hold a previous reading through a brief sensor miss.
            var temperature = window._diagnosticMode ? sample?.Resources.CpuTemperature : window._cpuTemperature?.Reading;
            var enabled = window._preferences.CpuTemperatureMonitoringEnabled || window._diagnosticMode && temperature is not null;
            return RecordSnapshot(AiSystemHealth.Capture(sample, DateTimeOffset.UtcNow, temperature, enabled, window._viewPaused));
        }

        private async Task<string?> SamplePerformanceAsync(AiSkillRequest request)
        {
            if (request.DurationSeconds is not (>= 1 and <= 60)) return null;
            var token = operation.Token;
            var start = operation.Clock.GetUtcNow();
            var end = start.AddSeconds(request.DurationSeconds.Value);
            // The processes to watch, busiest first. Fixed at the start, so a reused PID is never mistaken for one of them.
            ProcessLifetimeIdentity[]? targets = null;
            if (request.ProcessId is not null || request.Application is not null)
            {
                var current = window.Session.LatestFull;
                // A gap lists no processes, which does not mean the app is closed.
                if (!AiLiveProcessDetails.HasFreshProcesses(current, start)) return null;
                targets = AiSkillData.MatchProcesses(request.Application, request.ProcessId, current.Processes)
                    .Where(process => process.CreationTicks > 0).OrderByDescending(process => process.ObservedCpuPercent)
                    .Select(process => process.Identity).ToArray();
                if (targets.Length == 0)
                    return request.Application is { } name ? $"{AiSkillData.PublicName(name)}\n{Strings.CliNoMatches}" : null;
            }
            var samples = new List<MonitorSample>();
            var startedAt = operation.Clock.GetTimestamp();
            void Observe(MonitorSample sample)
            {
                if (sample.Timestamp <= start || sample.Timestamp > end || token.IsCancellationRequested ||
                    operation.Clock.GetElapsedTime(startedAt) >= TimeSpan.FromSeconds(request.DurationSeconds.Value)) return;
                samples.Add(targets is null ? sample : sample with
                {
                    Processes = sample.Processes.Where(process => targets.Contains(process.Identity))
                        .OrderBy(process => Array.IndexOf(targets, process.Identity)).ToArray()
                });
            }
            window.Session.LiveSampleRecorded += Observe;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(request.DurationSeconds.Value), operation.Clock, token);
            }
            finally
            {
                window.Session.LiveSampleRecorded -= Observe;
            }
            token.ThrowIfCancellationRequested();
            if (targets is not null)
                return AiProcessHistory.Capture(new(AiDataSources.ProcessHistory, ProcessId: request.ProcessId, Application: request.Application),
                    start, end, samples, NoteLead, matched: true);
            return AiSlowdown.Capture(samples, start, end, addLead: NoteLead);
        }

        private async Task<string> ReadRecorderStatusAsync(DateTimeOffset now)
        {
            var end = RollingUsageArchive.CompletedMinuteEnd(now);
            var start = end.AddHours(-1);
            var lines = new List<string> { Strings.History, Strings.Format(Strings.AiHistoryWindow,
                AiSkillData.Timestamp(start), AiSkillData.Timestamp(end)) };
            Append(window._resourceTrends, Strings.History);
            if (overrides.BackgroundTrends is not null || !window._diagnosticMode && BackgroundTrendReader.Supported)
            {
                try
                {
                    var archive = await (overrides.BackgroundTrends ?? MainWindow.LoadBackgroundArchiveAsync)(operation.Token);
                    Append(archive, Strings.BackgroundCollectionTitle);
                }
                catch (Exception error) when (AiText.IsHistoryReadFailure(error))
                {
                    lines.Add($"{Strings.BackgroundCollectionTitle}: {Strings.Unavailable}");
                }
            }
            return string.Join("\n", lines);

            void Append(ResourceTrendArchive archive, string label)
            {
                lines.Add(label);
                var all = archive.Snapshot().Buckets.Where(bucket => bucket.Values.Values.Any(value => value.Average.HasValue))
                    .ToArray();
                if (all.Length == 0) { lines.Add(Strings.AiHistoryNoReadings); return; }
                lines.Add(Strings.Format(Strings.AiHistoryTrendCoverage, AiSkillData.Timestamp(all[0].StartUtc),
                    AiSkillData.Timestamp(all[^1].StartUtc.AddMinutes(1)), all.Length));
                var seconds = all.Where(bucket => bucket.StartUtc >= start && bucket.StartUtc < end)
                    .Sum(bucket => bucket.Values.GetValueOrDefault(ResourceTrendMetric.Cpu)?.Average is not null
                        ? bucket.Values[ResourceTrendMetric.Cpu].ObservedSeconds : 0);
                lines.Add($"{Strings.CPU}: {AiHistorySkill.FormatDurationCoverage(end - start, Math.Max(0, 3600 - seconds))}");
            }
        }

        private async Task<string?> ReadSlowdownAsync(AiQuestionRange range, DateTimeOffset now, TimeZoneInfo zone)
        {
            var samples = spike?.Samples ?? window.Session.History.Samples;
            var selection = spike ?? (range.SlowdownTime is { } at ? new(at, samples) : null);
            var start = range.HistoryStart ?? (selection?.Center ?? now).AddSeconds(-30);
            var end = range.HistoryEnd ?? selection?.Center.AddSeconds(15) ?? now;
            if (spike is null && end > now) end = now;
            var traffic = spike is null ? window.Session.Connections.Captures : spike.Traffic ?? [];
            var probeTrends = spike?.Incident is null ? window._resourceTrends : null;
            string? retainedResources = null;
            if (spike is null && !HasSamples(samples, start, end))
            {
                (var recent, retainedResources) = await ReadRetainedSlowdownAsync(start, end, now, zone);
                samples = recent ?? samples;
            }
            return RecordSnapshot(AiSlowdown.Correlate(samples, traffic, probeTrends, start, end, selection, retainedResources, NoteLead),
                history: true);
        }

        /// <summary>Background samples for a period the desktop did not record, or else a summary of its minute trends.</summary>
        private async Task<(IReadOnlyList<MonitorSample>? Samples, string? Resources)> ReadRetainedSlowdownAsync(
            DateTimeOffset start, DateTimeOffset end, DateTimeOffset now, TimeZoneInfo zone)
        {
            var canReadBackground = !window._diagnosticMode && BackgroundTrendReader.Supported;
            try
            {
                if (canReadBackground && end > now.AddSeconds(-RecentResourceHistory.RetentionSeconds))
                {
                    var recent = await MainWindow.ReadBackgroundRecentSamplesAsync(now,
                        RecentResourceHistory.RetentionSeconds, operation.Token);
                    if (HasSamples(recent, start, end)) return (recent, null);
                }
                if (end - start < TimeSpan.FromMinutes(1)) return default;
                if (AiHistorySkill.DescribeSlowdownTrends(window._resourceTrends, start, end, zone, NoteLead) is { } desktop)
                    return (null, desktop);
                if (overrides.BackgroundTrends is null && !canReadBackground) return default;
                var archive = await (overrides.BackgroundTrends ?? MainWindow.LoadBackgroundArchiveAsync)(operation.Token);
                if (AiHistorySkill.DescribeSlowdownTrends(archive, start, end, zone, NoteLead) is { } summary)
                    return (null, $"{Strings.BackgroundCollectionTitle}\n{summary}");
            }
            catch (Exception error) when (AiText.IsHistoryReadFailure(error))
            {
                Trace.TraceWarning("Ask AI could not read background slowdown history: {0}", error.GetType().Name);
            }
            return default;
        }

        private static bool HasSamples(IReadOnlyList<MonitorSample> readings, DateTimeOffset start, DateTimeOffset end) =>
            readings.Any(sample => !sample.IsGap && sample.Timestamp > start && sample.Timestamp <= end);

        private string? ReadNetworkReliability(AiQuestionRange range, DateTimeOffset now)
        {
            var seconds = range.NetworkSeconds ?? AiNetworkReliability.DefaultSeconds;
            return RecordSnapshot(AiNetworkReliability.Capture(window._resourceTrends, window.Session.History.Samples,
                    range.ProbeStart ?? now.AddSeconds(-seconds), range.ProbeEnd ?? now),
                history: true);
        }

        private async Task<string?> ReadHistoryAsync(AiSkillRequest selection, AiQuestionRange range,
            DateTimeOffset now, TimeZoneInfo zone)
        {
            var canReadBackground = !window._diagnosticMode && BackgroundTrendReader.Supported;
            Func<CancellationToken, Task<IReadOnlyList<MonitorSample>>>? readBackgroundSamples = canReadBackground
                ? token => _backgroundSamples ??= MainWindow.ReadBackgroundRecentSamplesAsync(now, RecentResourceHistory.RetentionSeconds, token)
                : null;
            Func<CancellationToken, Task<ResourceTrendArchive>>? loadBackgroundTrends = overrides.BackgroundTrends is not null || canReadBackground
                ? token => _backgroundTrends ??= overrides.BackgroundTrends is { } read
                    ? read(token) : Task.Run(() => MainWindow.LoadBackgroundArchiveAsync(token), token)
                : null;
            var result = selection.Period == AiUsagePeriod.Last24Hours
                ? await AiHistorySkill.CaptureLastDayAsync(now, zone, window.Session.History.Samples, window._resourceTrends,
                    operation.Token, loadBackgroundTrends, OfferChart, NoteLead)
                : await AiHistorySkill.CaptureAsync(range.HistoryTime, now, zone,
                    window.Session.History.Samples, window._resourceTrends, operation.Token, readBackgroundSamples, loadBackgroundTrends,
                    lookbackMinutes: range.HistoryMinutes, peakMetric: selection.Metric,
                    intervalStart: range.HistoryStart, intervalEnd: range.HistoryEnd,
                    addChart: SupportsHistoryChart(selection.Metric) ? OfferChart : null, addLead: NoteLead);
            _historyStatus = result.Status;
            return RecordSnapshot(result.Context, history: true);
        }

        private string? ReadNetworkTraffic(AiSkillRequest selection, AiQuestionRange range, DateTimeOffset now)
        {
            var (capture, frame, owners, network, enabled) = window.ConnectionReadings(live: true);
            if (window._diagnosticMode && window.Session.LatestFull is { } latest)
                capture = new ConnectionCapture(latest, frame, owners, network);
            var totals = selection.Metric == AiSkillMetric.NetworkTotal;
            var result = AiNetworkTraffic.Capture(enabled, capture,
                totals ? window.Session.Connections.Captures : [], now, totals,
                range.NetworkSeconds ?? window._preferences.ConnectionTrafficSeconds, selection.Application, NoteLead);
            _networkStatus = result.Status;
            return RecordSnapshot(result.Context);
        }

        private string? ReadCurrentReadings(DateTimeOffset now)
        {
            var sample = LiveSample();
            var readings = AiCurrentReadings.Capture(sample, now, window._viewPaused);
            return readings is null ? null :
                RecordSnapshot($"{Strings.AiLivePerformance}\n{readings.ToDisplayText()}");
        }

        private string? ReadPerformanceAndUsage(AiSkillRequest selection, AiQuestionRange range, DateTimeOffset now)
        {
            var live = selection.Sources.HasFlag(AiDataSources.LivePerformance)
                ? AiSkillData.LivePerformance(LiveSample(), now, window._viewPaused, selection.Metric, NoteLead)
                : null;
            var usage = selection.Sources.HasFlag(AiDataSources.AppUsage)
                ? AiQuestionRange.RollingUsageMinutes(selection.Period) is { } minutes
                     ? AiSkillData.RecentAppUsage(window.Session.UsageHistory, now, selection.Metric, selection.Application, window._rollingUsage,
                         OfferChart, minutes, NoteLead)
                    : AiSkillData.AppUsage(window.Session.Usage, window.Session.LatestFull?.Timestamp, window._usageArchive,
                         now, selection.Metric, selection.Period, selection.Application, range.UsageDate, OfferChart, NoteLead)
                : null;
            RecordSnapshot(live);
            RecordSnapshot(usage);
            if (live is null && usage is null) return null;
            return selection.Sources == AiDataSources.Both
                ? (live ?? Strings.AiReadingsUnavailable) + "\n\n" + (usage ?? Strings.AiUsageUnavailable)
                : live ?? usage;
        }

        private string? RecordSnapshot(string? data, bool history = false)
        {
            if (data is not null) SnapshotLabels.Add(AiSnapshotLabel.FromContext(data, history));
            return data;
        }

        private static NetworkConnectionsFrame? ReadConnections()
        {
            try
            {
                return WindowsConnections.Capture();
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or PlatformNotSupportedException)
            {
                Trace.TraceWarning("Ask AI could not read the connection table: {0}", error.Message);
                return null;
            }
        }

        private async Task<string?> ReadDiskCapacityAsync()
        {
            var token = operation.Token;
            var reader = overrides.DiskCapacity ?? AiDiskCapacity.Read;
            var volumes = await Task.Run(() => reader(token), token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            return AiDiskCapacity.Format(volumes, DateTimeOffset.UtcNow);
        }

        internal static bool SupportsHistoryChart(AiSkillMetric metric) =>
            metric is AiSkillMetric.Cpu or AiSkillMetric.CpuTemperature or AiSkillMetric.GpuTemperature or
                AiSkillMetric.DiskLatency or AiSkillMetric.SecondaryDiskLatency or AiSkillMetric.Paging or
                AiSkillMetric.Commit or AiSkillMetric.Gpu or AiSkillMetric.Io or AiSkillMetric.SecondaryIo;
    }
}
