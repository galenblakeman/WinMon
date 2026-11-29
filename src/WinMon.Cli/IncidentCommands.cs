using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Cli;

internal static class IncidentCommands
{
    internal static Command Create(Func<IFrameSource> source, TextWriter output, TextWriter error) =>
        new("incident", Strings.FlightRecorderTitle) { Inspect(output, error), Record(source, output, error) };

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
            var recording = IncidentRecording.Load(result.GetValue(file)!);
            var selectedMetric = result.GetValue(metric) ?? recording.Metric;
            if (!IsResourceMetric(selectedMetric))
                throw new ArgumentException(Strings.FlightRecorderResource, "--metric");
            var samples = recording.Observations.Select(frame => frame.Sample).ToArray();
            if (samples.Length == 0) throw new InvalidDataException(Strings.FlightRecorderEmpty);
            var usePeak = result.GetValue(peak) || (result.GetValue(metric).HasValue && !result.GetValue(index).HasValue);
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
        var selected = recording.Observations[index];
        var traffic = metric == CaptureMetric.Network ? recording.Observations
            .Where(frame => frame.Network is not null).ToDictionary(frame => SampleKey.Of(frame.Sample),
                frame => new ConnectionCapture(frame.Sample, null, frame.Owners, frame.Network)) : null;
        var sample = selected.Sample;
        var selectedValue = sample.IsGap ? null : CaptureRules.Value(metric, sample);
        var comparison = IncidentTimeline.Compare(samples, sample, metric, traffic);
        var contributors = IncidentTimeline.ProcessReadings(sample, metric, traffic?.GetValueOrDefault(SampleKey.Of(sample)))
            .Where(row => row.Value.HasValue).Take(10).ToArray();
        var events = IncidentEventMapper.Map(recording.WindowsEvents, samples,
            recording.Observations.SelectMany(frame => frame.Owners));
        var trigger = recording.Trigger;
        if (format == "json")
        {
            await ReportCommand.Json(output, new
            {
                schemaVersion = 1, recordingVersion = recording.Version, metric = metric.ToString(),
                start = samples[0].Timestamp, end = samples[^1].Timestamp, observationCount = samples.Length,
                selectedIndex = index, sample.Timestamp, sample.IsGap, value = selectedValue,
                resourceUnit = ResourceUnit(metric), contributorUnit = ContributorUnit(metric),
                trigger = trigger is null ? null : new
                {
                    metric = trigger.Metric.ToString(), trigger.Target, trigger.Threshold, trigger.HoldSeconds,
                    trigger.Value, unit = TriggerUnit(trigger.Metric), observationIndex = recording.SelectedIndex,
                    timestamp = samples[recording.SelectedIndex].Timestamp,
                    process = trigger.Process is { } process ? new
                    {
                        pid = process.ProcessId, startToken = process.StartToken.ToString(CultureInfo.InvariantCulture),
                        domain = process.Domain.ToString(),
                        name = trigger.ProcessName
                    } : null
                },
                comparison = new { comparison.Before, comparison.During, comparison.After,
                    processes = comparison.Processes.Select(row => new
                    {
                        process = Identity(row.Process), row.Before, row.During, row.After, row.Change
                    }) },
                contributors = contributors.Select(row => new { process = Identity(row.Process), row.Value }),
                started = selected.Started?.Select(Identity), stopped = selected.Stopped?.Select(Identity),
                coverage = recording.WindowsEvents.Coverage.Select(item => new { item.Log, status = item.Status.ToString() }),
                recording.WindowsEvents.LimitReached,
                events = events.Select(row => new { row.Event, row.ObservationIndex, row.Approximate,
                    process = row.LinkedProcess is { } process ? Identity(process) : null })
            });
            return;
        }

        await output.WriteLineAsync($"{sample.Timestamp:O}  {metric}  {ReportCommand.Number(selectedValue)} {ResourceUnit(metric)}");
        if (trigger is not null)
        {
            var target = trigger.Process is { } process
                ? $"{SnapshotReport.SafeText(trigger.ProcessName ?? "")} ({process.ProcessId})"
                : SnapshotReport.SafeText(trigger.Target);
            await output.WriteLineAsync($"{samples[recording.SelectedIndex].Timestamp:O}  {trigger.Metric} {target}  " +
                $"{ReportCommand.Number(trigger.Value)} {TriggerUnit(trigger.Metric)}  " +
                $"(--threshold {ReportCommand.Number(trigger.Threshold)}, --for {trigger.HoldSeconds})");
        }
        TerminalRow Row(string name, IncidentTimeline.Reading before, IncidentTimeline.Reading during, IncidentTimeline.Reading after) =>
            new(name, [name, Reading(before), Reading(during), Reading(after)], "");
        ActivityCommands.Render(new TerminalTable(
            [Strings.Process, Strings.FlightRecorderBefore, Strings.FlightRecorderDuring, Strings.FlightRecorderAfter],
            [Row(metric.ToString(), comparison.Before, comparison.During, comparison.After),
                .. comparison.Processes.Select(row => Row($"{row.Process.Name} ({row.Process.ProcessId})",
                    row.Before, row.During, row.After))]), output, true);
        ActivityCommands.Render(new TerminalTable([Strings.FlightRecorderContributors, ContributorUnit(metric) ?? ""],
            contributors.Select(row => new TerminalRow("", [$"{row.Process.Name} ({row.Process.ProcessId})",
                ReportCommand.Number(row.Value)], "")).ToArray()), output, true);
        await output.WriteLineAsync(Strings.FlightRecorderEvents);
        foreach (var item in recording.WindowsEvents.Coverage)
            await output.WriteLineAsync($"{SnapshotReport.SafeText(item.Log)}  {item.Status}");
        if (recording.WindowsEvents.LimitReached) await output.WriteLineAsync(Strings.FlightRecorderEventLimit);
        foreach (var row in events)
            await output.WriteLineAsync($"{row.Event.Timestamp:O}  {SnapshotReport.SafeText(row.Event.Provider)}  {row.Event.EventId}");
    }

    private static string Reading(IncidentTimeline.Reading value) =>
        $"{ReportCommand.Number(value.Average)} ({value.Observations})";

    private static object Identity(ProcessUsage process) => new { pid = process.ProcessId, process.CreationTicks, process.Name, process.AppName };

    private static string ResourceUnit(CaptureMetric metric) => metric switch
    {
        CaptureMetric.Network => "Mbps",
        _ when CaptureRules.IsDiskLatency(metric) => "ms",
        _ when ThermalMetrics.IsTemperature(metric) => "°C",
        _ when ThermalMetrics.IsThermal(metric) => "0/1",
        _ => "%"
    };

    private static string? ContributorUnit(CaptureMetric metric) => metric switch
    {
        CaptureMetric.PrimaryDisk or CaptureMetric.SecondaryDisk or CaptureMetric.Network => "B/s",
        CaptureMetric.Memory => "B",
        _ when CaptureRules.IsDiskLatency(metric) => "B/s",
        _ when ThermalMetrics.IsThermal(metric) => null,
        _ => "%"
    };

    private static string TriggerUnit(CaptureMetric metric) => metric switch
    {
        CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork => "Mbps",
        CaptureMetric.ApplicationMemory or CaptureMetric.ServiceMemory => "MiB",
        CaptureMetric.Process or CaptureMetric.ApplicationCpu or CaptureMetric.ServiceCpu => Strings.AutoCapturePercentOfCore,
        _ => ResourceUnit(metric)
    };

    private static Command Record(Func<IFrameSource> source, TextWriter output, TextWriter error)
    {
        var file = new Argument<string>("file") { Description = Strings.FlightRecorderSave };
        var metric = new Option<CaptureMetric>("--metric") { Description = Strings.CaptureMetricLabel };
        var duration = ReportCommand.Count("--duration", Strings.CliIncidentDuration, 0, 1, 3600);
        var threshold = new Option<double?>("--threshold") { Description = Strings.CaptureThresholdHelp };
        var hold = ReportCommand.Count("--for", Strings.CaptureDurationHelp, 10, 1, 300);
        var target = new Option<string>("--target") { Description = Strings.CaptureTargetType };
        var network = new Option<bool>("--network") { Description = Strings.NetworkProcessMonitoringHeading };
        var command = new Command("record", Strings.FlightRecorderSave) { file, metric, duration, threshold, hold, target, network };
        ReportCommand.SetAction(command, error, async (result, token) =>
        {
            var path = Path.GetFullPath(result.GetValue(file)!);
            if (File.Exists(path)) throw new IOException(Strings.Format(Strings.CliRecordingFileExists, path));
            if (!Directory.Exists(Path.GetDirectoryName(path))) throw new DirectoryNotFoundException(Strings.FlightRecorderSaveFolderMissing);
            var selectedMetric = result.GetValue(metric);
            if (!Enum.IsDefined(selectedMetric)) throw new ArgumentException(Strings.FlightRecorderResource, "--metric");
            var trigger = result.GetValue(threshold);
            var seconds = result.GetValue(duration);
            if (trigger is null && seconds > 300) throw new ArgumentException(Strings.CliIncidentDuration, "--duration");
            var rule = new CaptureRuleSetting(selectedMetric, true, trigger ?? 0, result.GetValue(hold))
                { Target = result.GetValue(target)?.Trim() ?? "" };
            if (trigger is double value && (!double.IsFinite(value) || value != rule.Normalized().Threshold))
                throw new ArgumentException(Strings.CaptureThresholdHelp, "--threshold");
            if (rule.IsTargeted != (rule.Target.Length > 0) || rule.Target.Length > 512 || (rule.IsTargeted && trigger is null))
                throw new ArgumentException(Strings.CaptureTargetRequired, "--target");
            if (trigger is null && (selectedMetric != ResourceMetric(selectedMetric) || result.GetResult(hold) is { Implicit: false }))
                throw new ArgumentException(Strings.CaptureThresholdHelp, "--threshold");
            if (selectedMetric == CaptureMetric.CpuTemperature || selectedMetric is CaptureMetric.SecondaryDisk or
                CaptureMetric.SecondaryDiskLatency or CaptureMetric.SecondaryDiskTemperature)
                throw new ArgumentException(Strings.Unavailable, "--metric");
            var recording = await Collect(source, rule, trigger.HasValue, seconds == 0 ? (trigger.HasValue ? 300 : 30) : seconds,
                result.GetValue(network) || selectedMetric is CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork, token);
            if (recording is null)
            {
                await error.WriteLineAsync(trigger.HasValue ? Strings.CliIncidentNoTrigger : Strings.FlightRecorderEmpty);
                return 1;
            }
            var events = new WindowsHistoryEventReader().Read(recording.Observations.Min(frame => frame.Sample.Timestamp),
                recording.Observations.Max(frame => frame.Sample.Timestamp), token);
            token.ThrowIfCancellationRequested();
            (recording with { WindowsEvents = events }).Save(path, overwrite: false);
            await output.WriteLineAsync(SnapshotReport.SafeText(path));
            return 0;
        });
        return command;
    }

    internal static async Task<IncidentRecording?> Collect(Func<IFrameSource> source, CaptureRuleSetting rule,
        bool triggered, int seconds, bool network, CancellationToken token)
    {
        const int lead = 30, tail = 15, window = lead + tail + 2;
        var frames = new Queue<IncidentObservation>();
        var rules = triggered ? new CaptureRules([rule], TimeSpan.Zero, Environment.ProcessorCount) : null;
        MonitorSample? previous = null;
        SampleKey? fired = null;
        IncidentTrigger? trigger = null;
        double? firstMoment = null;
        var metric = ResourceMetric(rule.Metric);
        await ReportSampling.Run(source, network, 2, TimeSpan.FromSeconds(seconds + (triggered ? 0 : 1)),
            (session, full) =>
            {
                var sample = session.History.Latest ?? full;
                var capture = session.Connections.Find(sample);
                var changes = IncidentTimeline.Changes(previous, full);
                previous = full;
                var traffic = capture?.Network is { AllProcesses: false } observed
                    ? observed with { Flows = [], CurrentFlows = null } : null;
                var moment = SampleKey.Of(sample);
                firstMoment ??= moment.Moment;
                if (fired is { } end && moment.Moment > end.Moment + tail) return true;
                if (triggered && fired is null)
                    while (frames.TryPeek(out var oldest) && moment.Moment - SampleKey.Of(oldest.Sample).Moment > lead)
                        frames.Dequeue();
                if (fired is null && rules?.Observe(full, session.Services.Find(full), capture?.Network).FirstOrDefault() is { } hit)
                {
                    fired = moment;
                    trigger = new IncidentTrigger(hit.Rule.Metric, hit.Rule.Threshold, hit.Rule.Seconds, hit.Run[^1],
                        hit.Rule.Target, hit.Process?.Identity, hit.Process?.Name);
                }
                frames.Enqueue(new IncidentObservation(sample, traffic, traffic?.Owners ?? [], changes?.Started, changes?.Stopped));
                var limit = triggered ? window : seconds + 1;
                while (frames.Count > limit) frames.Dequeue();
                return triggered ? fired is { } completed && moment.Moment >= completed.Moment + tail :
                    moment.Moment - firstMoment.Value >= seconds - 0.1;
            }, token, diskTemperatures: rule.Metric == CaptureMetric.PrimaryDiskTemperature);
        if (frames.Count == 0 || (triggered && fired is null)) return null;
        var observations = frames.ToArray();
        var peak = fired is null ? IncidentTimeline.Peak([.. observations.Select(item => item.Sample)], metric) : null;
        var selected = fired is { } key
            ? Array.FindIndex(observations, frame => key.Matches(frame.Sample))
            : Array.FindIndex(observations, frame => ReferenceEquals(frame.Sample, peak));
        return new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency, observations,
            metric, selected >= 0 ? selected : observations.Length - 1) { Trigger = trigger };
    }

    private static CaptureMetric ResourceMetric(CaptureMetric metric) => metric switch
    {
        CaptureMetric.Process or CaptureMetric.ApplicationCpu or CaptureMetric.ServiceCpu => CaptureMetric.Cpu,
        CaptureMetric.ApplicationMemory or CaptureMetric.ServiceMemory => CaptureMetric.Memory,
        CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork => CaptureMetric.Network,
        _ => metric
    };

    internal static bool IsResourceMetric(CaptureMetric metric) =>
        Enum.IsDefined(metric) && metric == ResourceMetric(metric);
}
