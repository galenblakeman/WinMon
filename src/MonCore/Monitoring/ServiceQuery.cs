using System.Globalization;

namespace MonCore.Monitoring;

/// <summary>Shared filtering and ordering policy for service groups, as on the desktop Services tab.</summary>
public static class ServiceQuery
{
    /// <summary>
    /// Returns groups matching <paramref name="filter"/> and <paramref name="status"/> (0 all, 1 running,
    /// 2 stopped), ordered by <paramref name="sort"/> (0 CPU, 1 private memory, 2 I/O, 3 name) and then by
    /// display name. The filter matches SCM and display names, and also observed process names and PIDs unless
    /// <paramref name="matchProcesses"/> is false.
    /// </summary>
    public static IReadOnlyList<ServiceGroup> Select(IReadOnlyList<ServiceGroup> groups, ServiceRanking ranking,
        int sort, string filter, int status = 0, bool matchProcesses = true)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(ranking);
        ArgumentNullException.ThrowIfNull(filter);

        var query = filter.Trim();
        var filtered = groups.Where(group => Matches(group, query, matchProcesses) && MatchesStatus(group, status));
        var ordered = sort switch
        {
            1 => filtered.OrderByDescending(group => Metrics(ranking, group)?.PrivateBytes),
            2 => filtered.OrderByDescending(group => Metrics(ranking, group)?.Io),
            3 => filtered.OrderBy(DisplayName, StringComparer.CurrentCultureIgnoreCase),
            _ => filtered.OrderByDescending(group => Metrics(ranking, group)?.Cpu)
        };
        return [.. ordered.ThenBy(DisplayName, StringComparer.CurrentCultureIgnoreCase)];
    }

    // A group whose services all disappeared has no name and sorts first.
    private static string DisplayName(ServiceGroup group) => group.Services.FirstOrDefault()?.DisplayName ?? "";

    private static ServiceMetrics? Metrics(ServiceRanking ranking, ServiceGroup group)
    {
        return ranking.Groups.GetValueOrDefault(group.Key);
    }

    private static bool MatchesStatus(ServiceGroup group, int status)
    {
        return status switch
        {
            1 => group.Services.Any(service => service.State == 4),
            2 => group.Services.Any(service => service.State == 1),
            _ => true
        };
    }

    private static bool Matches(ServiceGroup group, string query, bool matchProcesses)
    {
        return query.Length == 0 ||
               group.Services.Any(service =>
                   service.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   service.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)) ||
               (matchProcesses && group.Processes.Any(process =>
                   process.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || process.ProcessId
                       .ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal)));
    }
}
