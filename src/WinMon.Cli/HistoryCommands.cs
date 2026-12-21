using System.CommandLine;
using System.CommandLine.Parsing;
using System.Diagnostics;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Cli;

internal static class HistoryCommands
{
    internal const string DesktopTrendsFile = "resource-trends.json.gz";
    internal const string CliTrendsFile = "cli-resource-trends.json.gz";
    internal const string CliHistoryFile = "cli-history.bin";

    internal static Command Create(TextWriter output, TextWriter error, TimeProvider clock)
    {
        return new Command("history", Strings.History)
            { Investigate(output, error, clock), Export(output, error, clock), Trends(output, error, clock) };
    }

    private static Command Investigate(TextWriter output, TextWriter error, TimeProvider clock)
    {
        var file = new Option<string>("--file") { Description = Strings.CliRecordingArchiveFile };
        var cli = new Option<bool>("--cli") { Description = Strings.CliWatch };
        var at = new Option<DateTimeOffset?>("--at") { Description = Strings.ExportTime };
        var metric = new Option<CaptureMetric>("--metric") { Description = Strings.FlightRecorderResource };
        var format = ReportCommand.Format();
        var command = new Command("investigate", Strings.FlightRecorderDetailedHistory)
            { file, cli, at, metric, format };
        ReportCommand.SetAction(command, error, async (result, token) =>
        {
            var selectedMetric = result.GetValue(metric);
            if (!IncidentCommands.IsResourceMetric(selectedMetric))
                throw new ArgumentException(Strings.FlightRecorderResource, "--metric");
            var input = ResolvePath(result, file, cli, RestartHistory.NormalFileName, CliHistoryFile);
            using var archive = OpenHistory(input, FileShare.Read | FileShare.Delete);
            var session = ReadHistory(archive, result.GetValue(file) is null ? clock.GetUtcNow() : null);
            var samples = session.History.Samples.ToArray();
            var timestamp = result.GetValue(at);
            var selection = timestamp.HasValue
                ? samples.OrderBy(sample => (sample.Timestamp - timestamp.Value).Duration()).First()
                : IncidentTimeline.Peak(samples, selectedMetric);
            if (selection is null || (timestamp.HasValue &&
                                      (selection.Timestamp - timestamp.Value).Duration() > TimeSpan.FromSeconds(2)))
                throw new InvalidDataException(Strings.HistorySelectedUnavailable);

            var selected = Array.IndexOf(samples, selection);
            var changes = IncidentTimeline.Changes(selected == 0 ? null : samples[selected - 1], selection);
            var traffic = session.Connections.Captures.ToDictionary(frame => SampleKey.Of(frame.Sample));
            var frames = samples.Select((sample, index) =>
            {
                var capture = traffic.GetValueOrDefault(SampleKey.Of(sample));
                return new IncidentObservation(sample, capture?.Network, capture?.Owners ?? [],
                    index == selected ? changes?.Started : null, index == selected ? changes?.Stopped : null);
            }).ToArray();
            var events = new WindowsHistoryEventReader().Read(samples.Min(sample => sample.Timestamp),
                samples.Max(sample => sample.Timestamp), token);
            var recording = new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
                frames, selectedMetric, selected) { WindowsEvents = events };
            token.ThrowIfCancellationRequested();
            await IncidentCommands.WriteSummary(recording, samples, selectedMetric, selected, result.GetValue(format)!,
                output);
            return 0;
        });
        return command;
    }

    private static Command Trends(TextWriter output, TextWriter error, TimeProvider clock)
    {
        var file = new Option<string>("--file") { Description = Strings.CliRecordingArchiveFile };
        var cli = new Option<bool>("--cli") { Description = Strings.CliWatch };
        var days = new Option<int>("--days")
            { Description = Strings.FlightRecorderTrendRange, DefaultValueFactory = _ => 1 };
        days.Validators.Add(ValidateTrendDays);
        var metric = new Option<ResourceTrendMetric>("--metric") { Description = Strings.FlightRecorderResource };
        var format = ReportCommand.Format();
        var command = new Command("trends", Strings.FlightRecorderLongerTrends) { file, cli, days, metric, format };
        ReportCommand.SetAction(command, error, async (result, token) =>
        {
            var path = ResolvePath(result, file, cli, DesktopTrendsFile, CliTrendsFile);
            if (result.GetValue(file) is not null && !File.Exists(path)) throw new FileNotFoundException(path);
            var archive = await ResourceTrendArchive.LoadAsync(path, token);
            var end = clock.GetUtcNow();
            var duration = TimeSpan.FromDays(result.GetValue(days));
            var selected = result.GetValue(metric);
            if (!Enum.IsDefined(selected)) throw new ArgumentException(Strings.FlightRecorderResource, "--metric");
            var buckets = archive.GetBuckets(end, duration).ToDictionary(bucket => bucket.StartUtc);
            var minute = new DateTimeOffset(end.UtcTicks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute,
                TimeSpan.Zero);
            var rows = Enumerable.Range(0, (int)duration.TotalMinutes + 1)
                .Select(offset => minute - duration + TimeSpan.FromMinutes(offset))
                .Where(start => start < end && start.AddMinutes(1) > end - duration)
                .Select(start =>
                {
                    var value = buckets.GetValueOrDefault(start)?.Values.GetValueOrDefault(selected);
                    return new TrendRow(start, value?.Average, value?.Average is not null ? value.Maximum : null,
                        value?.Average is not null && value.PeakUtcTicks is { } ticks
                            ? new DateTimeOffset(ticks, TimeSpan.Zero)
                            : null,
                        value?.ObservedSeconds, value?.Break.ToString(), value?.DeviceId, value?.DeviceLabel);
                }).ToArray();
            token.ThrowIfCancellationRequested();
            if (result.GetValue(format) == "json")
                await ReportCommand.Json(output, new
                {
                    schemaVersion = 1, metric = selected.ToString(),
                    startUtc = end - duration, endUtc = end, minutes = rows
                });
            else
                TerminalTableRenderer.Render(new TerminalTable([
                        Strings.ExportTime, selected.ToString(),
                        Strings.FlightRecorderPeak, Strings.FlightRecorderMoment, Strings.FlightRecorderResource
                    ],
                    rows.Where(row => row.ObservedSeconds.HasValue).Select(row => new TerminalRow("",
                    [
                        row.StartUtc.ToString("O"), ReportCommand.Number(row.Average), ReportCommand.Number(row.Peak),
                        row.PeakUtc?.ToString("O") ?? "", row.DeviceLabel ?? ""
                    ], "")).ToArray(), Strings.CliResourceHistory), output, true);
            return 0;
        });
        return command;
    }

    private static Command Export(TextWriter output, TextWriter error, TimeProvider clock)
    {
        var file = new Option<string>("--file") { Description = Strings.CliRecordingArchiveFile };
        var cli = new Option<bool>("--cli") { Description = Strings.CliWatch };
        var path = new Option<string>("--output") { Description = Strings.ExportFileName, Required = true };
        var seconds = TerminalCommandSupport.Count("--seconds", Strings.ExportChartRange, 3600, 1, 3600);
        var kind = new Option<string>("--kind")
            { Description = Strings.ExportData, DefaultValueFactory = _ => "resources" };
        var kinds = new Dictionary<string, CsvExportKind>(StringComparer.Ordinal)
        {
            ["resources"] = CsvExportKind.ResourceHistory, ["processes"] = CsvExportKind.ProcessSamples,
            ["usage"] = CsvExportKind.UsageTotals, ["services"] = CsvExportKind.Services,
            ["connections"] = CsvExportKind.Connections, ["traffic"] = CsvExportKind.NetworkTraffic
        };
        kind.AcceptOnlyFromAmong(kinds.Keys.ToArray());
        var command = new Command("export", Strings.ExportRetainedHistory) { file, cli, path, seconds, kind };
        ReportCommand.SetAction(command, error, async (result, token) =>
        {
            var input = ResolvePath(result, file, cli, RestartHistory.NormalFileName, CliHistoryFile);
            var destination = Path.GetFullPath(result.GetValue(path)!);
            if (StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(input), destination))
                throw new ArgumentException(Strings.ExportFileName, "--output");
            // Keep the source open without delete sharing until the CSV is published. This also
            // protects it when different Windows paths resolve to the same file.
            using var archive = OpenHistory(input, FileShare.Read);
            var session = ReadHistory(archive, result.GetValue(file) is null ? clock.GetUtcNow() : null);
            var span = result.GetValue(seconds);
            var selected = CsvExport.SelectSamples(session.History.Samples, span);
            var start = SampleKey.Of(selected[0]).Moment;
            var exportKind = kinds[result.GetValue(kind)!];
            var usage = exportKind == CsvExportKind.UsageTotals ? session.UsageHistory.Query(selected[^1], span) : null;
            if (exportKind == CsvExportKind.UsageTotals && usage is null)
                throw new InvalidDataException(Strings.ExportNoData);
            var services = exportKind == CsvExportKind.Services
                ? session.Services.Frames.Where(frame => SampleKey.Of(frame.Sample).Moment >= start).ToArray()
                : null;
            var connections = exportKind is CsvExportKind.Connections or CsvExportKind.NetworkTraffic
                ? session.Connections.Captures.Where(frame => SampleKey.Of(frame.Sample).Moment >= start).ToArray()
                : null;
            token.ThrowIfCancellationRequested();
            CsvExport.Write(destination, exportKind, selected, [], default, 0, 0, services, connections, usage);
            await output.WriteLineAsync(SnapshotReport.SafeText(destination));
            return 0;
        });
        return command;
    }

    private static FileStream OpenHistory(string path, FileShare sharing)
    {
        return new FileStream(path, FileMode.Open, FileAccess.Read, sharing, 1 << 16);
    }

    private static MonitorSession ReadHistory(Stream input, DateTimeOffset? liveTime)
    {
        const int retentionSeconds = 3600;
        IReadOnlyList<MonitorSample> samples;
        InvestigationHistory? investigation;
        if (liveTime is { } now)
        {
            (samples, _, investigation) = RestartHistory.ReadNormal(input, RestartClock.System, now, retentionSeconds)
                                          ?? throw new InvalidDataException(Strings.ExportNoData);
        }
        else
        {
            var archive = RestartHistory.ReadNormalArchive(input, RestartClock.System)
                          ?? throw new InvalidDataException(Strings.ExportNoData);
            (samples, investigation) = (archive.Samples, archive.Investigation);
        }

        var session = new MonitorSession(() => new WindowsFrameSource(), () => new SamplingOptions(), _ => { });
        session.History.Resize(retentionSeconds);
        foreach (var sample in samples) session.Record(sample);
        session.RestoreInvestigation(investigation);
        if (session.History.Samples.Count == 0) throw new InvalidDataException(Strings.ExportNoData);
        return session;
    }

    private static string ResolvePath(ParseResult result, Option<string> file, Option<bool> cli,
        string desktopName, string cliName)
    {
        var explicitPath = result.GetValue(file);
        var useCli = result.GetValue(cli);
        if (explicitPath is not null && useCli) throw new ArgumentException("--file / --cli");
        return explicitPath ?? ReportCommand.DataPath(useCli ? cliName : desktopName);
    }

    private static void ValidateTrendDays(OptionResult result)
    {
        if (int.TryParse(result.Tokens.LastOrDefault()?.Value, out var value) && value is not (1 or 7))
            result.AddError(Strings.CliArchiveDays);
    }

    private sealed record TrendRow(
        DateTimeOffset StartUtc,
        double? Average,
        double? Peak,
        DateTimeOffset? PeakUtc,
        double? ObservedSeconds,
        string? Break,
        string? DeviceId,
        string? DeviceLabel);
}