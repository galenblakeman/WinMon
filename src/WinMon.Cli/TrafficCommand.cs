using System.CommandLine;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Cli;

internal static class TrafficCommand
{
    internal static Command Create(Func<IFrameSource> source, TextWriter output, TextWriter error)
    {
        var duration = ReportCommand.Count("--duration", Strings.CliTrafficDuration, 20, 1, 60);
        var top = ReportCommand.Count("--top", Strings.CliTop, 20, 0, 1000);
        var sort = new Option<string>("--sort") { Description = Strings.CliSort, DefaultValueFactory = _ => "received" };
        sort.AcceptOnlyFromAmong("received", "sent", "receive", "send");
        var filter = new Option<string>("--filter") { Description = Strings.CliFilter, DefaultValueFactory = _ => "" };
        var format = ReportCommand.Format();
        var command = new Command("traffic", Strings.ExportTraffic) { duration, top, sort, filter, format };
        ReportCommand.SetAction(command, error, async (result, token) =>
        {
            var history = new List<ConnectionCapture>();
            ConnectionCapture? latest = null;
            double? start = null;
            var seconds = result.GetValue(duration);
            var state = await ReportSampling.Run(source, true, 2, TimeSpan.FromSeconds(seconds + 1), (session, sample) =>
            {
                // Earlier observations contribute coverage only. Keep lifetime and flow data from the last one.
                if (latest is { } previous)
                {
                    var coverage = previous.Network is { } frame
                        ? new ProcessNetworkFrame(frame.TimestampQpc, frame.Frequency, frame.Quality, [])
                            { AllProcesses = frame.AllProcesses }
                        : null;
                    history.Add(previous with { Network = coverage });
                }
                latest = new ConnectionCapture(sample, null, [], session.Connections.Find(sample)?.Network);
                var moment = ProcessRanking.Moment(sample);
                start ??= moment;
                return moment - start.Value >= seconds - 0.1;
            }, token);
            if (latest is not null) history.Add(latest);
            var report = CreateReport(history, state, seconds, result.GetValue(sort)!, result.GetValue(filter)!, result.GetValue(top));
            if (result.GetValue(format) == "json") await ReportCommand.Json(output, report);
            else
                ActivityCommands.Render(new TerminalTable(
                    [Strings.Process, Strings.ConnectionsReceived, Strings.ConnectionsSent,
                        Strings.ConnectionsReceiveRate, Strings.ConnectionsSendRate],
                    report.Apps.Select(app => new TerminalRow("",
                        [app.Name ?? string.Join(", ", app.Lifetimes.Select(item => item.Pid)),
                            Bytes(app.ReceivedBytes), Bytes(app.SentBytes),
                            Rate(app.ReceiveBytesPerSecond), Rate(app.SendBytesPerSecond)], "")).ToArray(),
                    report.Available ? (report.Incomplete ? Strings.NetworkProcessMonitoringIncomplete : Strings.NetworkProcessMonitoringActive)
                        : Strings.NetworkProcessMonitoringUnavailable), output, true);
            return report.Available ? 0 : 1;
        });
        return command;
    }

    internal static TrafficReport CreateReport(IReadOnlyList<ConnectionCapture> history, NetworkTrafficState state,
        int requestedSeconds, string sort, string filter, int top)
    {
        var end = history.LastOrDefault();
        var network = end?.Network;
        var usable = history.Select(capture => capture.Network?.Quality.HasFlag(ProcessNetworkQuality.WarmingUp) == true
            ? capture with { Network = null } : capture).ToArray();
        var totals = ConnectionTrafficTotals.Build(usable, end, seconds: 0);
        var elapsed = end is null ? 0 : ProcessRanking.Moment(end.Sample) - ProcessRanking.Moment(history[0].Sample);
        var incomplete = totals.Incomplete || elapsed < requestedSeconds - 0.1 || totals.CoveredSeconds < elapsed - 0.1;
        var matches = totals.Available && network is not null ? Group(network, totals, filter) : [];
        var sorted = sort switch
        {
            "sent" => matches.OrderByDescending(app => app.SentBytes),
            "receive" => matches.OrderByDescending(app => app.ReceiveBytesPerSecond),
            "send" => matches.OrderByDescending(app => app.SendBytesPerSecond),
            _ => matches.OrderByDescending(app => app.ReceivedBytes)
        };
        var apps = sorted.ThenBy(app => app.Name, StringComparer.OrdinalIgnoreCase).ThenBy(app => app.Lifetimes[0].Pid).ToArray();
        return new TrafficReport(1, history.FirstOrDefault()?.Sample.Timestamp, end?.Sample.Timestamp,
            requestedSeconds, totals.CoveredSeconds, state.ToString(), totals.Available,
            incomplete, totals.Available ? network?.AllProcesses : null, (int)(network?.Quality ?? ProcessNetworkQuality.Unavailable),
            apps.Length, top == 0 ? apps : apps.Take(top).ToArray());
    }

    private static IEnumerable<TrafficApp> Group(ProcessNetworkFrame network, ConnectionTrafficTotals totals, string filter)
    {
        var owners = network.Owners.DistinctBy(owner => owner.Identity).ToDictionary(owner => owner.Identity);
        var groups = network.Processes.Select(reading =>
        {
            var identity = new ProcessLifetimeIdentity(reading.ProcessId, reading.CreationTicks, ProcessLifetimeIdentity.WindowsFileTime);
            var owner = owners.GetValueOrDefault(identity);
            return (Reading: reading, Identity: identity, Owner: owner,
                Key: owner is not null ? ConnectionQuery.OwnerKey(owner) : $"pid:{reading.ProcessId}:{reading.CreationTicks}");
        }).GroupBy(row => row.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var first = group.First().Owner;
            var name = first is null ? null : first.AppName.Length > 0 ? first.AppName : first.Name;
            if (filter.Length > 0 && !group.Any(row =>
                row.Reading.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(filter, StringComparison.Ordinal) ||
                (row.Owner is { } owner && (owner.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                owner.AppName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                owner.ImagePath.Contains(filter, StringComparison.OrdinalIgnoreCase))))) continue;
            var identities = group.Select(row => row.Identity).ToArray();
            var available = identities.Any(totals.Processes.ContainsKey);
            var bytes = totals.Sum(identities);
            double?[] receive = [.. group.Select(row => row.Reading.ReceiveBytesPerSecond)];
            double?[] send = [.. group.Select(row => row.Reading.SendBytesPerSecond)];
            yield return new TrafficApp(name, first?.ImagePath,
                group.Select(row => new TrafficLifetime(row.Reading.ProcessId, row.Reading.CreationTicks)).ToArray(),
                available ? bytes.Received : null, available ? bytes.Sent : null,
                receive.Any(rate => rate.HasValue) ? receive.Sum() : null,
                send.Any(rate => rate.HasValue) ? send.Sum() : null,
                receive.Count(rate => rate.HasValue), send.Count(rate => rate.HasValue));
        }
    }

    private static string Bytes(long? bytes) => bytes is { } value ? Controls.UsageText.Bytes(value) : Strings.MissingReading;
    private static string Rate(double? rate) => rate is { } value ? Controls.TableMetricText.IoRate(value) : Strings.MissingReading;

    internal sealed record TrafficReport(int SchemaVersion, DateTimeOffset? Start, DateTimeOffset? End, int RequestedSeconds,
        double ObservedSeconds, string ServiceState, bool Available, bool Incomplete, bool? AllProcesses, int Quality,
        int MatchedApps, IReadOnlyList<TrafficApp> Apps);

    internal sealed record TrafficApp(string? Name, string? ImagePath, IReadOnlyList<TrafficLifetime> Lifetimes,
        long? ReceivedBytes, long? SentBytes, double? ReceiveBytesPerSecond, double? SendBytesPerSecond,
        int ReceiveRateLifetimes, int SendRateLifetimes);

    internal sealed record TrafficLifetime(int Pid, long CreationTicks);
}
