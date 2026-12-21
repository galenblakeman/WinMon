using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using MonCore.Headless;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Cli;

internal static class IncidentCommands
{
    // A null interval samples once a second; tests pass a shorter one with synthetic sample times.
    internal static Command Create(Func<IFrameSource> source, TextWriter output, TextWriter error,
        TimeSpan? interval = null)
    {
        return new Command("incident", Strings.FlightRecorderTitle)
        {
            Inspect(output, error), Record(source, output, error, interval), Watch(source, output, error, interval)
        };
    }

    private static Command Inspect(TextWriter output, TextWriter error)
    {
        var file = new Argument<string>("file") { Description = Strings.FlightRecorderOpen };
        var format = ReportCommand.Format();
        var metric = new Option<CaptureMetric?>("--metric") { Description = Strings.FlightRecorderResource };
        var index = new Option<int?>("--index") { Description = Strings.FlightRecorderMoment };
        var peak = new Option<bool>("--peak") { Description = Strings.FlightRecorderPeak };
        var command = new Command("inspect", Strings.FlightRecorderOpen) { file, format, metric, index, peak };
        ReportCommand.SetAction(command, error, async (result, token) =>
        {
            var recording = await new SavedIncidentFileProvider().ReadAsync(result.GetValue(file)!, token);
            var selectedMetric = result.GetValue(metric) ?? recording.Metric;
            if (!IsResourceMetric(selectedMetric))
                throw new ArgumentException(Strings.FlightRecorderResource, "--metric");
            var samples = recording.Observations.Select(frame => frame.Sample).ToArray();
            if (samples.Length == 0) throw new InvalidDataException(Strings.FlightRecorderEmpty);
            var usePeak = result.GetValue(peak) ||
                          (result.GetValue(metric).HasValue && !result.GetValue(index).HasValue);
            if (result.GetValue(peak) && result.GetValue(index).HasValue)
                throw new ArgumentException("--index / --peak");
            var selected = usePeak
                ? Array.IndexOf(samples, IncidentTimeline.Peak(samples, selectedMetric))
                : result.GetValue(index) ?? recording.SelectedIndex;
            if (selected < 0 || selected >= samples.Length)
                throw new ArgumentException(Strings.FlightRecorderEmpty, usePeak ? "--peak" : "--index");
            token.ThrowIfCancellationRequested();
            await WriteSummary(recording, samples, selectedMetric, selected, result.GetValue(format)!, output);
            return 0;
        });
        return command;
    }

    internal static async Task WriteSummary(IncidentRecording recording, MonitorSample[] samples, CaptureMetric metric,
        int index, string format, TextWriter output)
    {
        var summary = CreateSummary(recording, samples, metric, index);
        if (format == "json")
        {
            await WriteJsonSummary(recording, samples, metric, index, summary, output);
            return;
        }

        await WriteTextSummary(recording, samples, metric, summary, output);
    }

    private static IncidentSummary CreateSummary(IncidentRecording recording, MonitorSample[] samples,
        CaptureMetric metric, int index)
    {
        var selected = recording.Observations[index];
        var traffic = metric == CaptureMetric.Network
            ? recording.Observations
                .Where(frame => frame.Network is not null).ToDictionary(frame => SampleKey.Of(frame.Sample),
                    frame => new ConnectionCapture(frame.Sample, null, frame.Owners, frame.Network))
            : null;
        var sample = selected.Sample;
        var selectedValue = sample.IsGap ? null : CaptureRules.Value(metric, sample);
        var comparison = IncidentTimeline.Compare(samples, sample, metric, traffic);
        var contributors = IncidentTimeline
            .ProcessReadings(sample, metric, traffic?.GetValueOrDefault(SampleKey.Of(sample)))
            .Where(row => row.Value.HasValue).Take(10).ToArray();
        var events = IncidentEventMapper.Map(recording.WindowsEvents, samples,
            recording.Observations.SelectMany(frame => frame.Owners));
        return new IncidentSummary(selected, selectedValue, comparison, contributors, events);
    }

    private static Task WriteJsonSummary(IncidentRecording recording, MonitorSample[] samples, CaptureMetric metric,
        int index,
        IncidentSummary summary, TextWriter output)
    {
        return ReportCommand.Json(output, new
        {
            schemaVersion = 1, recordingVersion = recording.Version, metric = metric.ToString(),
            start = samples[0].Timestamp, end = samples[^1].Timestamp, observationCount = samples.Length,
            selectedIndex = index, summary.Sample.Timestamp, summary.Sample.IsGap, value = summary.Value,
            resourceUnit = ResourceUnit(metric), contributorUnit = ContributorUnit(metric),
            trigger = JsonTrigger(recording.Trigger, recording.SelectedIndex, samples),
            comparison = JsonComparison(summary.Comparison),
            contributors = summary.Contributors.Select(row => new { process = Identity(row.Process), row.Value }),
            started = summary.Selected.Started?.Select(Identity), stopped = summary.Selected.Stopped?.Select(Identity),
            coverage =
                recording.WindowsEvents.Coverage.Select(item => new { item.Log, status = item.Status.ToString() }),
            recording.WindowsEvents.LimitReached,
            events = summary.Events.Select(JsonEvent)
        });
    }

    private static object? JsonTrigger(IncidentTrigger? trigger, int selectedIndex, MonitorSample[] samples)
    {
        return trigger is null
            ? null
            : new
            {
                metric = trigger.Metric.ToString(), trigger.Target, trigger.Threshold, trigger.HoldSeconds,
                trigger.ConsecutiveProbes, trigger.Value, unit = TriggerUnit(trigger.Metric), observationIndex = selectedIndex,
                timestamp = samples[selectedIndex].Timestamp,
                process = trigger.Process is { } process
                    ? new
                    {
                        pid = process.ProcessId, startToken = process.StartToken.ToString(CultureInfo.InvariantCulture),
                        domain = process.Domain.ToString(), name = trigger.ProcessName
                    }
                    : null
            };
    }

    private static object JsonComparison(IncidentTimeline.Comparison comparison)
    {
        return new
        {
            comparison.Before, comparison.During, comparison.After,
            processes = comparison.Processes.Select(row => new
                { process = Identity(row.Process), row.Before, row.During, row.After, row.Change })
        };
    }

    private static object JsonEvent(IncidentEventMapping row)
    {
        return new
        {
            row.Event, row.ObservationIndex, row.Approximate,
            process = row.LinkedProcess is { } process ? Identity(process) : null
        };
    }

    private static async Task WriteTextSummary(IncidentRecording recording, MonitorSample[] samples,
        CaptureMetric metric,
        IncidentSummary summary, TextWriter output)
    {
        await output.WriteLineAsync(
            $"{summary.Sample.Timestamp:O}  {metric}  {ReportCommand.Number(summary.Value)} {ResourceUnit(metric)}");
        await WriteTrigger(recording, samples, output);
        RenderComparison(metric, summary.Comparison, output);
        if (IncidentTimeline.SupportsProcessAttribution(metric))
            RenderContributors(metric, summary.Contributors, output);
        await WriteEvents(recording.WindowsEvents, summary.Events, output);
    }

    private static async Task WriteTrigger(IncidentRecording recording, MonitorSample[] samples, TextWriter output)
    {
        if (recording.Trigger is not { } trigger) return;
        var selected = samples[recording.SelectedIndex];
        var target = trigger.Process is { } process
            ? $"{SnapshotReport.SafeText(trigger.ProcessName ?? "")} ({process.ProcessId})"
            : SnapshotReport.SafeText(trigger.Target);
        var hold = trigger.ConsecutiveProbes is { } count
            ? count.ToString(CultureInfo.CurrentCulture) + " " + Strings.CaptureProbeCount
            : $"--for {trigger.HoldSeconds}";
        var timeout = trigger.Metric == CaptureMetric.NetworkProbeTimeout;
        var reading = timeout ? Strings.NetworkProbeTimedOut :
            $"{ReportCommand.Number(trigger.Value)} {TriggerUnit(trigger.Metric)}";
        var condition = timeout ? hold : $"--threshold {ReportCommand.Number(trigger.Threshold)}, {hold}";
        await output.WriteLineAsync($"{selected.Timestamp:O}  {trigger.Metric} {target}  {reading}  ({condition})");
    }

    private static void RenderComparison(CaptureMetric metric, IncidentTimeline.Comparison comparison,
        TextWriter output)
    {
        TerminalRow Row(string name, IncidentTimeline.Reading before, IncidentTimeline.Reading during,
            IncidentTimeline.Reading after)
        {
            return new TerminalRow(name, [name, Reading(before), Reading(during), Reading(after)], "");
        }

        ActivityCommands.Render(new TerminalTable(
            [Strings.Process, Strings.FlightRecorderBefore, Strings.FlightRecorderDuring, Strings.FlightRecorderAfter],
            [
                Row(metric.ToString(), comparison.Before, comparison.During, comparison.After),
                .. comparison.Processes.Select(row => Row($"{row.Process.Name} ({row.Process.ProcessId})",
                    row.Before, row.During, row.After))
            ]), output, true);
    }

    private static void RenderContributors(CaptureMetric metric,
        IReadOnlyList<IncidentTimeline.ProcessReading> contributors, TextWriter output)
    {
        ActivityCommands.Render(new TerminalTable([Strings.FlightRecorderContributors, ContributorUnit(metric) ?? ""],
            contributors.Select(row => new TerminalRow("", [
                $"{row.Process.Name} ({row.Process.ProcessId})",
                ReportCommand.Number(row.Value)
            ], "")).ToArray()), output, true);
    }

    private static async Task WriteEvents(IncidentEventResult events, IReadOnlyList<IncidentEventMapping> mappings,
        TextWriter output)
    {
        await output.WriteLineAsync(Strings.FlightRecorderEvents);
        foreach (var item in events.Coverage)
            await output.WriteLineAsync($"{SnapshotReport.SafeText(item.Log)}  {item.Status}");
        if (events.LimitReached) await output.WriteLineAsync(Strings.FlightRecorderEventLimit);
        foreach (var row in mappings)
            await output.WriteLineAsync(
                $"{row.Event.Timestamp:O}  {SnapshotReport.SafeText(row.Event.Provider)}  {row.Event.EventId}");
    }

    private sealed record IncidentSummary(
        IncidentObservation Selected,
        double? Value,
        IncidentTimeline.Comparison Comparison,
        IReadOnlyList<IncidentTimeline.ProcessReading> Contributors,
        IReadOnlyList<IncidentEventMapping> Events)
    {
        internal MonitorSample Sample => Selected.Sample;
    }

    private static string Reading(IncidentTimeline.Reading value)
    {
        return $"{ReportCommand.Number(value.Average)} ({value.Observations})";
    }

    private static object Identity(ProcessUsage process)
    {
        return new { pid = process.ProcessId, process.CreationTicks, process.Name, process.AppName };
    }

    private static string ResourceUnit(CaptureMetric metric)
    {
        return metric switch
        {
            CaptureMetric.Network => "Mbps",
            CaptureMetric.PagingReadsPerSecond => "reads/s",
            _ when CaptureRules.IsDiskLatency(metric) => "ms",
            _ when ThermalMetrics.IsTemperature(metric) => "°C",
            _ when ThermalMetrics.IsThermal(metric) => "0/1",
            _ => "%"
        };
    }

    private static string? ContributorUnit(CaptureMetric metric)
    {
        return metric switch
        {
            CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk or CaptureMetric.Network => "B/s",
            CaptureMetric.Memory => "B",
            _ when CaptureRules.IsDiskLatency(metric) => "B/s",
            _ when !IncidentTimeline.SupportsProcessAttribution(metric) => null,
            _ => "%"
        };
    }

    private static string TriggerUnit(CaptureMetric metric)
    {
        return metric switch
        {
            CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork => "Mbps",
            CaptureMetric.ApplicationMemory or CaptureMetric.ServiceMemory => "MiB",
            CaptureMetric.NetworkProbeLatency => "ms",
            CaptureMetric.NetworkProbeTimeout => "timeout",
            CaptureMetric.Process or CaptureMetric.ApplicationCpu or CaptureMetric.ServiceCpu => Strings
                .AutoCapturePercentOfCore,
            _ => ResourceUnit(metric)
        };
    }

    private static Command Record(Func<IFrameSource> source, TextWriter output, TextWriter error,
        TimeSpan? interval)
    {
        var file = new Argument<string>("file") { Description = Strings.FlightRecorderSave };
        var metric = new Option<CaptureMetric>("--metric") { Description = Strings.CaptureMetricLabel };
        var duration = ReportCommand.Count("--duration", Strings.CliIncidentDuration, 0, 1, 3600);
        var threshold = new Option<double?>("--threshold") { Description = Strings.CaptureThresholdHelp };
        var hold = ReportCommand.Count("--for", Strings.CaptureDurationHelp, 10, 1, 300);
        var target = new Option<string>("--target") { Description = Strings.CaptureTargetType };
        var network = new Option<bool>("--network") { Description = Strings.NetworkProcessMonitoringHeading };
        var command = new Command("record", Strings.FlightRecorderSave)
            { file, metric, duration, threshold, hold, target, network };
        ReportCommand.SetAction(command, error, (result, token) => RecordAsync(source, output, error,
            new RecordRequest(result.GetValue(file)!, result.GetValue(metric), result.GetValue(duration),
                result.GetValue(threshold), result.GetValue(hold), result.GetValue(target), result.GetValue(network),
                result.GetResult(hold) is { Implicit: false }), interval, token));
        return command;
    }

    private static async Task<int> RecordAsync(Func<IFrameSource> source, TextWriter output, TextWriter error,
        RecordRequest request, TimeSpan? interval,
        CancellationToken token)
    {
        var path = ValidateOutputPath(request.File);
        var rule = CreateRecordRule(request);
        var recording = await Collect(source, rule, request.Threshold.HasValue, RecordSeconds(request),
            NeedsNetwork(request.Metric, request.Network), token, interval);
        if (recording is null)
        {
            await error.WriteLineAsync(request.Threshold.HasValue
                ? Strings.CliIncidentNoTrigger
                : Strings.FlightRecorderEmpty);
            return 1;
        }

        SaveRecording(recording, path, token);
        await output.WriteLineAsync(SnapshotReport.SafeText(path));
        return 0;
    }

    private static Command Watch(Func<IFrameSource> source, TextWriter output, TextWriter error,
        TimeSpan? interval)
    {
        var folder = new Argument<string>("folder") { Description = Strings.AutoCaptureFolder };
        var metric = new Option<CaptureMetric>("--metric") { Description = Strings.CaptureMetricLabel };
        var threshold = new Option<double>("--threshold")
            { Description = Strings.CliIncidentThreshold, Required = true };
        var hold = ReportCommand.Count("--for", Strings.CaptureDurationHelp, 10, 1, 300);
        var target = new Option<string>("--target") { Description = Strings.CaptureTargetType };
        var network = new Option<bool>("--network") { Description = Strings.NetworkProcessMonitoringHeading };
        var keep = ReportCommand.Count("--keep", Strings.CliIncidentKeep, 20, 1, 100);
        var command = new Command("watch", Strings.CliIncidentWatch)
            { folder, metric, threshold, hold, target, network, keep };
        ReportCommand.SetAction(command, error, async (result, token) =>
        {
            var rule = CreateRecordRule(new RecordRequest(result.GetValue(folder)!, result.GetValue(metric), 0,
                result.GetValue(threshold), result.GetValue(hold), result.GetValue(target), result.GetValue(network),
                false));
            var path = Path.GetFullPath(result.GetValue(folder)!);
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException(Strings.FlightRecorderSaveFolderMissing);
            await WatchAsync(source, output, error, path, rule, NeedsNetwork(rule.Metric, result.GetValue(network)),
                result.GetValue(keep), interval, token);
            return 0;
        });
        return command;
    }

    private static async Task WatchAsync(Func<IFrameSource> source, TextWriter output, TextWriter error, string path,
        CaptureRuleSetting rule, bool network, int keep, TimeSpan? interval, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var folder = new RetainedIncidentFolder(path, keep,
            () => error.WriteLine(Strings.CliIncidentRetentionDeferred));
        var collector = new IncidentCollector(rule, true, 0, true);

        void Publish(CancellationToken eventsToken)
        {
            if (collector.TakeRecording() is not { } recording) return;
            var destination = folder.NextPath();
            try
            {
                SaveRecording(recording, destination, eventsToken);
            }
            catch (OperationCanceledException) when (eventsToken.IsCancellationRequested)
            {
                recording.Save(destination, false);
            }

            folder.Retain(destination);
            output.WriteLine(SnapshotReport.SafeText(destination));
            output.Flush();
        }

        try
        {
            await ReportSampling.Run(source, network, 2, null, (session, sample) =>
            {
                folder.Prune();
                if (collector.CaptureHasEnded(SampleKey.Of(sample))) Publish(token);
                if (collector.Observe(session, sample)) Publish(token);
                return false;
            }, token, rule.Metric == CaptureMetric.PrimaryDiskTemperature, interval);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Publish(token);
            throw;
        }
    }

    private static string ValidateOutputPath(string file)
    {
        var path = Path.GetFullPath(file);
        if (File.Exists(path)) throw new IOException(Strings.Format(Strings.CliRecordingFileExists, path));
        if (!Directory.Exists(Path.GetDirectoryName(path)))
            throw new DirectoryNotFoundException(Strings.FlightRecorderSaveFolderMissing);
        return path;
    }

    private static CaptureRuleSetting CreateRecordRule(RecordRequest request)
    {
        ValidateMetric(request.Metric);
        ValidateUntriggeredDuration(request);
        var rule = BuildRecordRule(request);
        ValidateRecordRule(request, rule);
        return rule;
    }

    private static void ValidateMetric(CaptureMetric metric)
    {
        if (!Enum.IsDefined(metric)) throw new ArgumentException(Strings.FlightRecorderResource, "--metric");
    }

    private static void ValidateUntriggeredDuration(RecordRequest request)
    {
        if (request.Threshold is null && request.Duration > 300)
            throw new ArgumentException(Strings.CliIncidentDuration, "--duration");
    }

    private static CaptureRuleSetting BuildRecordRule(RecordRequest request)
    {
        return new CaptureRuleSetting(request.Metric, true, request.Threshold ?? 0, request.Hold)
            { Target = request.Target?.Trim() ?? "" };
    }

    private static void ValidateRecordRule(RecordRequest request, CaptureRuleSetting rule)
    {
        ValidateThreshold(request, rule);
        ValidateTarget(request, rule);
        ValidateUntriggeredOptions(request);
        ValidateRecordMetric(request.Metric);
    }

    private static void ValidateThreshold(RecordRequest request, CaptureRuleSetting rule)
    {
        if (request.Threshold is not { } value) return;
        if (!double.IsFinite(value) || value != rule.Normalized().Threshold)
            throw new ArgumentException(Strings.Format(Strings.AutoCaptureInvalidThreshold,
                rule.IsNetwork ? 0.1 : 1, CaptureRuleSetting.MaximumThreshold(rule.Metric)), "--threshold");
    }

    private static void ValidateTarget(RecordRequest request, CaptureRuleSetting rule)
    {
        if (TargetIsValid(request, rule)) return;
        throw new ArgumentException(Strings.CaptureTargetRequired, "--target");
    }

    private static bool TargetIsValid(RecordRequest request, CaptureRuleSetting rule)
    {
        var targetPresent = rule.Target.Length > 0;
        if (rule.IsTargeted != targetPresent || rule.Target.Length > 512) return false;
        return !rule.IsTargeted || request.Threshold.HasValue;
    }

    private static void ValidateUntriggeredOptions(RecordRequest request)
    {
        if (request.Threshold is not null) return;
        if (request.Metric != ResourceMetric(request.Metric) || request.HoldSpecified)
            throw new ArgumentException(Strings.CaptureThresholdHelp, "--threshold");
    }

    private static void ValidateRecordMetric(CaptureMetric metric)
    {
        if (!CaptureRules.IsProbeMetric(metric) && metric is not (CaptureMetric.CommitUtilizationPercent or
                CaptureMetric.PagingReadsPerSecond or CaptureMetric.CpuTemperature or CaptureMetric.SecondaryDisk or
                CaptureMetric.SecondaryDiskLatency or CaptureMetric.SecondaryDiskTemperature)) return;
        throw new ArgumentException(Strings.Unavailable, "--metric");
    }

    private static int RecordSeconds(RecordRequest request)
    {
        return request.Duration == 0 ? request.Threshold.HasValue ? 300 : 30 : request.Duration;
    }

    private static bool NeedsNetwork(CaptureMetric metric, bool network)
    {
        return network ? true : IsNetworkMetric(metric);
    }

    private static bool IsNetworkMetric(CaptureMetric metric)
    {
        return metric is CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork;
    }

    private static void SaveRecording(IncidentRecording recording, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var events = new WindowsHistoryEventReader().Read(recording.Observations.Min(frame => frame.Sample.Timestamp),
            recording.Observations.Max(frame => frame.Sample.Timestamp), token);
        token.ThrowIfCancellationRequested();
        (recording with { WindowsEvents = events }).Save(path, false);
    }

    private sealed record RecordRequest(
        string File,
        CaptureMetric Metric,
        int Duration,
        double? Threshold,
        int Hold,
        string? Target,
        bool Network,
        bool HoldSpecified);

    internal static async Task<IncidentRecording?> Collect(Func<IFrameSource> source, CaptureRuleSetting rule,
        bool triggered, int seconds, bool network, CancellationToken token, TimeSpan? interval = null)
    {
        var collector = new IncidentCollector(rule, triggered, seconds);
        await ReportSampling.Run(source, network, 2, TimeSpan.FromSeconds(seconds + (triggered ? 0 : 1)),
            collector.Observe, token, rule.Metric == CaptureMetric.PrimaryDiskTemperature, interval);
        return collector.CreateRecording();
    }

    private sealed class IncidentCollector(CaptureRuleSetting rule, bool triggered, int seconds, bool recurring = false)
    {
        private const int Lead = 30;
        private const int Tail = 15;
        private readonly Queue<IncidentObservation> _frames = new();

        private readonly CaptureRules? _rules = triggered
            ? new CaptureRules([rule], TimeSpan.FromSeconds(recurring ? Tail + 1 : 0), Environment.ProcessorCount)
            : null;

        private MonitorSample? _previous;
        private SampleKey? _fired;
        private IncidentTrigger? _trigger;
        private double? _firstMoment;

        internal bool Observe(MonitorSession session, MonitorSample full)
        {
            var sample = session.History.Latest ?? full;
            var capture = session.Connections.Find(sample);
            var changes = IncidentTimeline.Changes(_previous, full);
            _previous = full;
            var traffic = CaptureTraffic(capture);
            var moment = SampleKey.Of(sample);
            _firstMoment ??= moment.Moment;
            if (CaptureHasEnded(moment)) return true;
            TrimLead(moment);
            CaptureTrigger(session, full, capture?.Network, moment);
            _frames.Enqueue(new IncidentObservation(sample, traffic, traffic?.Owners ?? [], changes?.Started,
                changes?.Stopped));
            TrimFrames();
            return CaptureIsComplete(moment);
        }

        private static ProcessNetworkFrame? CaptureTraffic(ConnectionCapture? capture)
        {
            return capture?.Network is { AllProcesses: false } observed
                ? observed with { Flows = [], CurrentFlows = null }
                : null;
        }

        internal bool CaptureHasEnded(SampleKey moment)
        {
            return _fired is { } end && moment.Moment > end.Moment + Tail;
        }

        private void TrimLead(SampleKey moment)
        {
            if (!triggered || _fired is not null) return;
            while (_frames.TryPeek(out var oldest) && moment.Moment - SampleKey.Of(oldest.Sample).Moment > Lead)
                _frames.Dequeue();
        }

        private void CaptureTrigger(MonitorSession session, MonitorSample full, ProcessNetworkFrame? network,
            SampleKey moment)
        {
            if (_fired is not null && !recurring) return;
            var hit = _rules?.Observe(full, session.Services.Find(full), network).FirstOrDefault();
            if (hit is null || _fired is not null) return;
            _fired = moment;
            _trigger = new IncidentTrigger(hit.Rule.Metric, hit.Rule.Threshold, hit.Rule.Seconds, hit.Run[^1],
                hit.Rule.Target, hit.Process?.Identity, hit.Process?.Name);
        }

        private void TrimFrames()
        {
            var limit = triggered ? Lead + Tail + 2 : seconds + 1;
            while (_frames.Count > limit) _frames.Dequeue();
        }

        private bool CaptureIsComplete(SampleKey moment)
        {
            return triggered
                ? _fired is { } completed && moment.Moment >= completed.Moment + Tail
                : moment.Moment - _firstMoment!.Value >= seconds - 0.1;
        }

        internal IncidentRecording? TakeRecording()
        {
            var result = CreateRecording();
            _fired = null;
            _trigger = null;
            return result;
        }

        internal IncidentRecording? CreateRecording()
        {
            if (_frames.Count == 0 || (triggered && _fired is null)) return null;
            var observations = _frames.ToArray();
            var metric = ResourceMetric(rule.Metric);
            var peak = _fired is null
                ? IncidentTimeline.Peak([.. observations.Select(item => item.Sample)], metric)
                : null;
            var selected = _fired is { } key
                ? Array.FindIndex(observations, frame => key.Matches(frame.Sample))
                : Array.FindIndex(observations, frame => ReferenceEquals(frame.Sample, peak));
            return new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency, observations,
                metric, selected >= 0 ? selected : observations.Length - 1) { Trigger = _trigger };
        }
    }

    private static CaptureMetric ResourceMetric(CaptureMetric metric)
    {
        return metric switch
        {
            CaptureMetric.Process or CaptureMetric.ApplicationCpu or CaptureMetric.ServiceCpu => CaptureMetric.Cpu,
            CaptureMetric.ApplicationMemory or CaptureMetric.ServiceMemory => CaptureMetric.Memory,
            CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork => CaptureMetric.Network,
            _ => metric
        };
    }

    internal static bool IsResourceMetric(CaptureMetric metric)
    {
        return Enum.IsDefined(metric) && metric == ResourceMetric(metric);
    }
}
