using System.CommandLine;
using System.Globalization;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;

namespace WinMon.Cli;

internal static class TrafficCommand
{
    internal static Command Create(Func<IFrameSource> source, TextWriter output, TextWriter error)
    {
        var duration = TerminalCommandSupport.Count("--duration", Strings.CliTrafficDuration, 20, 1, 60);
        var top = TerminalCommandSupport.Count("--top", Strings.CliTop, 20, 0, 1000);
        var sort = new Option<string>("--sort")
            { Description = Strings.CliSort, DefaultValueFactory = _ => "received" };
        sort.AcceptOnlyFromAmong("received", "sent", "receive", "send");
        var filter = new Option<string>("--filter") { Description = Strings.CliFilter, DefaultValueFactory = _ => "" };
        var format = ReportCommand.Format();
        var command = new Command("traffic", Strings.ExportTraffic) { duration, top, sort, filter, format };
        ReportCommand.SetAction(command, error, (result, token) => ExecuteAsync(source, output, result, token,
            duration, top, sort, filter, format));
        return command;
    }

    private static async Task<int> ExecuteAsync(Func<IFrameSource> source, TextWriter output, ParseResult result,
        CancellationToken token, Option<int> duration, Option<int> top, Option<string> sort, Option<string> filter,
        Option<string> format)
    {
        var seconds = result.GetValue(duration);
        var collector = new TrafficCollector(seconds);
        var state = await ReportSampling.Run(source, true, 2, TimeSpan.FromSeconds(seconds + 1), collector.Observe,
            token);
        var report = CreateReport(collector.Complete(), state, seconds, result.GetValue(sort)!,
            result.GetValue(filter)!, result.GetValue(top));
        await WriteReport(output, report, result.GetValue(format)!);
        return report.Available ? 0 : 1;
    }

    private static Task WriteReport(TextWriter output, TrafficReport report, string format)
    {
        if (format == "json") return ReportCommand.Json(output, report);
        TerminalTableRenderer.Render(new TerminalTable(
            [
                Strings.Process, Strings.ConnectionsReceived, Strings.ConnectionsSent,
                Strings.ConnectionsReceiveRate, Strings.ConnectionsSendRate
            ],
            report.Apps.Select(RenderRow).ToArray(), ReportNote(report)), output, true);
        return Task.CompletedTask;
    }

    private static TerminalRow RenderRow(TrafficApp app)
    {
        return new TerminalRow("",
        [
            app.Name ?? string.Join(", ", app.Lifetimes.Select(item => item.Pid)),
            Bytes(app.ReceivedBytes), Bytes(app.SentBytes), Rate(app.ReceiveBytesPerSecond),
            Rate(app.SendBytesPerSecond)
        ], "");
    }

    private static string ReportNote(TrafficReport report)
    {
        return report.Available
            ? report.Incomplete ? Strings.NetworkProcessMonitoringIncomplete : Strings.NetworkProcessMonitoringActive
            : Strings.NetworkProcessMonitoringUnavailable;
    }

    internal static TrafficReport CreateReport(IReadOnlyList<ConnectionCapture> history, NetworkTrafficState state,
        int requestedSeconds, string sort, string filter, int top)
    {
        var end = history.LastOrDefault();
        var network = end?.Network;
        var usable = history.Select(RemoveWarmingUpNetwork).ToArray();
        var totals = ConnectionTrafficTotals.Build(usable, end, 0);
        var incomplete = IsIncomplete(history, end, totals, requestedSeconds);
        var apps = Sort(network, totals, filter, sort).ToArray();
        return new TrafficReport(1, history.FirstOrDefault()?.Sample.Timestamp, end?.Sample.Timestamp,
            requestedSeconds, totals.CoveredSeconds, state.ToString(), totals.Available,
            incomplete, totals.Available ? network?.AllProcesses : null,
            (int)(network?.Quality ?? ProcessNetworkQuality.Unavailable),
            apps.Length, top == 0 ? apps : apps.Take(top).ToArray());
    }

    private static ConnectionCapture RemoveWarmingUpNetwork(ConnectionCapture capture)
    {
        return capture.Network?.Quality.HasFlag(ProcessNetworkQuality.WarmingUp) == true
            ? capture with { Network = null }
            : capture;
    }

    private static bool IsIncomplete(IReadOnlyList<ConnectionCapture> history, ConnectionCapture? end,
        ConnectionTrafficTotals totals, int requestedSeconds)
    {
        var elapsed = end is null ? 0 : ProcessRanking.Moment(end.Sample) - ProcessRanking.Moment(history[0].Sample);
        return totals.Incomplete || elapsed < requestedSeconds - 0.1 || totals.CoveredSeconds < elapsed - 0.1;
    }

    private static IOrderedEnumerable<TrafficApp> Sort(ProcessNetworkFrame? network, ConnectionTrafficTotals totals,
        string filter, string sort)
    {
        var matches = totals.Available && network is not null ? Group(network, totals, filter) : [];
        return SortByMetric(matches, sort).ThenBy(app => app.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(app => app.Lifetimes[0].Pid);
    }

    private static IOrderedEnumerable<TrafficApp> SortByMetric(IEnumerable<TrafficApp> apps, string sort)
    {
        return sort switch
        {
            "sent" => apps.OrderByDescending(app => app.SentBytes),
            "receive" => apps.OrderByDescending(app => app.ReceiveBytesPerSecond),
            "send" => apps.OrderByDescending(app => app.SendBytesPerSecond),
            _ => apps.OrderByDescending(app => app.ReceivedBytes)
        };
    }

    private static IEnumerable<TrafficApp> Group(ProcessNetworkFrame network, ConnectionTrafficTotals totals,
        string filter)
    {
        var owners = network.Owners.DistinctBy(owner => owner.Identity).ToDictionary(owner => owner.Identity);
        var groups = network.Processes.Select(reading => ToGroupRow(reading, owners))
            .GroupBy(row => row.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var first = group.First().Owner;
            if (MatchesFilter(group, filter)) yield return CreateApp(group, first, totals);
        }
    }

    private static GroupRow ToGroupRow(ProcessNetworkReading reading,
        IReadOnlyDictionary<ProcessLifetimeIdentity, ProcessUsage> owners)
    {
        var identity = new ProcessLifetimeIdentity(reading.ProcessId, reading.CreationTicks,
            ProcessLifetimeIdentity.WindowsFileTime);
        var owner = owners.GetValueOrDefault(identity);
        return new GroupRow(reading, identity, owner,
            owner is not null ? ConnectionQuery.OwnerKey(owner) : $"pid:{reading.ProcessId}:{reading.CreationTicks}");
    }

    private static bool MatchesFilter(IEnumerable<GroupRow> group, string filter)
    {
        return filter.Length == 0 || group.Any(row =>
            row.Reading.ProcessId.ToString(CultureInfo.InvariantCulture)
                .Contains(filter, StringComparison.Ordinal) ||
            MatchesOwner(row.Owner, filter));
    }

    private static bool MatchesOwner(ProcessUsage? owner, string filter)
    {
        return owner is { } value &&
               (value.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                value.AppName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                value.ImagePath.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    private static TrafficApp CreateApp(IEnumerable<GroupRow> group, ProcessUsage? owner,
        ConnectionTrafficTotals totals)
    {
        var identities = group.Select(row => row.Identity).ToArray();
        var available = identities.Any(totals.Processes.ContainsKey);
        var bytes = totals.Sum(identities);
        var receive = group.Select(row => row.Reading.ReceiveBytesPerSecond).ToArray();
        var send = group.Select(row => row.Reading.SendBytesPerSecond).ToArray();
        return new TrafficApp(AppName(owner), owner?.ImagePath, group.Select(ToLifetime).ToArray(),
            available ? bytes.Received : null, available ? bytes.Sent : null, SumRates(receive), SumRates(send),
            receive.Count(rate => rate.HasValue), send.Count(rate => rate.HasValue));
    }

    private static string? AppName(ProcessUsage? owner)
    {
        return owner is null ? null : owner.AppName.Length > 0 ? owner.AppName : owner.Name;
    }

    private static TrafficLifetime ToLifetime(GroupRow row)
    {
        return new TrafficLifetime(row.Reading.ProcessId, row.Reading.CreationTicks);
    }

    private static double? SumRates(IEnumerable<double?> rates)
    {
        return rates.Any(rate => rate.HasValue) ? rates.Sum() : null;
    }

    private static string Bytes(long? bytes)
    {
        return bytes is { } value ? UsageText.Bytes(value) : Strings.MissingReading;
    }

    private static string Rate(double? rate)
    {
        return rate is { } value ? TableMetricText.IoRate(value) : Strings.MissingReading;
    }

    internal sealed class TrafficCollector(int seconds)
    {
        private readonly List<ConnectionCapture> _history = [];
        private ConnectionCapture? _latest;
        private double? _start;

        internal bool Observe(MonitorSession session, MonitorSample sample)
        {
            AddCoverageOnlyCapture();
            _latest = new ConnectionCapture(sample, null, [], session.Connections.Find(sample)?.Network);
            var moment = ProcessRanking.Moment(sample);
            _start ??= moment;
            return moment - _start.Value >= seconds - 0.1;
        }

        internal IReadOnlyList<ConnectionCapture> Complete()
        {
            if (_latest is not null) _history.Add(_latest);
            return _history;
        }

        private void AddCoverageOnlyCapture()
        {
            if (_latest is not { } previous) return;
            var coverage = previous.Network is { } frame
                ? new ProcessNetworkFrame(frame.TimestampQpc, frame.Frequency, frame.Quality, [])
                    { AllProcesses = frame.AllProcesses, CounterSessionId = frame.CounterSessionId }
                : null;
            _history.Add(previous with { Network = coverage });
        }
    }

    private sealed record GroupRow(
        ProcessNetworkReading Reading,
        ProcessLifetimeIdentity Identity,
        ProcessUsage? Owner,
        string Key);

    internal sealed record TrafficReport(
        int SchemaVersion,
        DateTimeOffset? Start,
        DateTimeOffset? End,
        int RequestedSeconds,
        double ObservedSeconds,
        string ServiceState,
        bool Available,
        bool Incomplete,
        bool? AllProcesses,
        int Quality,
        int MatchedApps,
        IReadOnlyList<TrafficApp> Apps);

    internal sealed record TrafficApp(
        string? Name,
        string? ImagePath,
        IReadOnlyList<TrafficLifetime> Lifetimes,
        long? ReceivedBytes,
        long? SentBytes,
        double? ReceiveBytesPerSecond,
        double? SendBytesPerSecond,
        int ReceiveRateLifetimes,
        int SendRateLifetimes);

    internal sealed record TrafficLifetime(int Pid, long CreationTicks);
}