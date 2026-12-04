using System.Globalization;
using MonCore.Monitoring;

namespace WinMon.Cli;

internal sealed class ActivityReport(
    ActivitySamples samples,
    Func<TerminalTable> buildTable,
    Func<ActivityReport.ReportEntries> buildEntries)
{
    internal TerminalTable Table
    {
        get
        {
            var table = buildTable();
            return samples.Available ? table : table with { Note = Strings.Unavailable + " · " + table.Note };
        }
    }

    internal object Data
    {
        get
        {
            var latest = samples.Latest;
            var (entries, truncated) = buildEntries();
            return new
            {
                schemaVersion = 1, kind = samples.Kind, sinceUtc = samples.Since.ToUniversalTime(),
                timestampUtc = latest.Full.Timestamp.ToUniversalTime(), available = samples.Available,
                isGap = latest.Full.IsGap, samplingError = latest.Error?.ToString(),
                intervalSeconds = latest.Full.IntervalSeconds,
                observedSeconds = samples.ObservedSeconds, ipv4 = latest.Connections?.Ipv4,
                ipv6 = latest.Connections?.Ipv6,
                machineBusyTicks = samples.Usage?.MachineBusyTicks, returnedCount = entries.Length, truncated, entries
            };
        }
    }

    internal static ActivityReport Create(ActivitySamples samples, int sort, string filter, int top)
    {
        return samples.Kind switch
        {
            "services" => CreateServices(samples, sort, filter, top),
            "usage" => CreateUsage(samples, sort, filter, top),
            _ => CreateConnections(samples, sort, filter, top)
        };
    }

    private static ActivityReport CreateServices(ActivitySamples samples, int sort, string filter, int top)
    {
        if (samples.Latest.Services is not { Available: true } latest)
            return new(samples, () => ServicesTab.Empty(samples.Latest.Services is not null), () => new([], false));

        var ranking = ServiceRanking.Build(samples.Services, true);
        var ordered = ServicesTab.SelectGroups(latest, ranking, sort, filter, 0);
        // One extra match tells JSON callers whether Top hid any rows.
        var groups = (top > 0 ? ordered.Take(top + 1) : ordered).ToArray();
        var selected = Limit(groups, top);
        return new(samples, () => ServicesTab.BuildRows(selected, ranking, true), () =>
            new ReportEntries(selected.Select(group => (object)new
            {
                services = group.Services.Select(s => new { s.Name, s.DisplayName, s.State, pid = s.ProcessId })
                    .ToArray(),
                sharedHost = group.Shared,
                processes = group.Processes.Select(p => new
                {
                    pid = p.ProcessId, startToken = p.CreationTicks.ToString(CultureInfo.InvariantCulture),
                    domain = p.LifetimeDomain.ToString(), p.Name
                }).ToArray(),
                cpuPercent = ranking.Groups.GetValueOrDefault(group.Key)?.Cpu,
                privateBytes = ranking.Groups.GetValueOrDefault(group.Key)?.PrivateBytes,
                ioBytesPerSecond = ranking.Groups.GetValueOrDefault(group.Key)?.Io
            }).ToArray(), top > 0 && groups.Length > top));
    }

    private static ActivityReport CreateUsage(ActivitySamples samples, int sort, string filter, int top)
    {
        var ledger = samples.Usage!;
        return new(samples, () => UsageTab.Build(ledger.Apps, ledger.Since, ledger.MachineBusyTicks,
            samples.Latest.Full.Timestamp, sort, filter, false, top), () =>
        {
            var apps = UsageQuery.Select(ledger.Apps, sort, filter, false, top > 0 ? top + 1 : 0,
                a => a.AppName.Length > 0 ? a.AppName : a.Name);
            return new ReportEntries(Limit(apps, top).Select(a => (object)new
            {
                a.Name, a.AppName, a.CpuTicks, a.IoBytes, a.GpuSeconds, a.Lifetimes, a.Running,
                lastActiveUtc = a.LastActive?.Timestamp.ToUniversalTime()
            }).ToArray(), top > 0 && apps.Count > top);
        });
    }

    private static ActivityReport CreateConnections(ActivitySamples samples, int sort, string filter, int top)
    {
        var latest = samples.Latest;
        var owners = new Dictionary<(int Pid, long Created), ProcessUsage>(latest.Full.Processes.Count);
        foreach (var process in latest.Full.Processes)
            if (process.LifetimeDomain == ProcessLifetimeDomain.WindowsFileTime)
                owners.TryAdd((process.ProcessId, process.CreationTicks), process);
        var connections = (latest.Connections?.Connections ?? []).Select(c => (Connection: c,
                Owner: c.ProcessCreationTicks is { } created ? owners.GetValueOrDefault((c.ProcessId, created)) : null))
            .Where(row => filter.Length == 0 ||
                          row.Connection.ProcessId.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                          row.Owner?.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) == true);
        var ordered = sort == 0
            ? connections.OrderBy(row => row.Connection.ProcessId)
            : connections.OrderBy(row => row.Owner?.Name, StringComparer.OrdinalIgnoreCase);
        var rows = (top > 0 ? ordered.Take(top + 1) : ordered).ToArray();
        var selected = Limit(rows, top);
        return new(samples, () => new TerminalTable([Strings.ProcessColumn, Strings.CliPid, Strings.ConnectionsTab],
                selected.Select(row => new TerminalRow("", [
                    row.Owner?.Name ?? Strings.Unavailable, row.Connection.ProcessId.ToString(),
                    $"{row.Connection.Protocol} {row.Connection.LocalEndpoint} → {row.Connection.RemoteEndpoint}"
                ], "")).ToArray()),
            () => new ReportEntries(selected.Select(row =>
            {
                var c = row.Connection;
                return (object)new
                {
                    pid = c.ProcessId, name = row.Owner?.Name,
                    startToken = c.ProcessCreationTicks?.ToString(CultureInfo.InvariantCulture),
                    domain = c.ProcessCreationTicks is null ? null : "WindowsFileTime",
                    protocol = c.Protocol.ToString(), state = c.State?.ToString(),
                    localAddress = c.LocalEndpoint.Address.ToString(), localPort = c.LocalEndpoint.Port,
                    remoteAddress = c.RemoteEndpoint?.Address.ToString(), remotePort = c.RemoteEndpoint?.Port
                };
            }).ToArray(), top > 0 && rows.Length > top));
    }

    private static IEnumerable<T> Limit<T>(IEnumerable<T> rows, int top)
    {
        return top > 0 ? rows.Take(top) : rows;
    }

    internal sealed record ReportEntries(object[] Rows, bool Truncated);
}