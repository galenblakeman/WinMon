using System.Security.Principal;
using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Past per-app traffic that background collection recorded, merged across the files this account can open.</summary>
/// <param name="OwnRecorded">Whether the caller's own account has a traffic file.</param>
/// <param name="FilesRead">Account and system files that were read.</param>
/// <param name="FilesUnreadable">Files Windows refused, such as other accounts' files for a standard user.</param>
/// <param name="FilesDamaged">Files that could not be decoded.</param>
public sealed record BackgroundAppTrafficResult(
    AppTrafficPeriod Period,
    DateTimeOffset SinceUtc,
    DateTimeOffset UntilUtc,
    bool OwnRecorded,
    int FilesRead,
    int FilesUnreadable,
    int FilesDamaged);

public static class BackgroundAppTraffic
{
    /// <summary>The collector saves the open hour every five minutes, so the latest few minutes may be missing.</summary>
    public static readonly TimeSpan CheckpointDelay = TimeSpan.FromMinutes(5);

    /// <summary>First network service that admits the background collector; earlier ones refuse its connection.</summary>
    public static readonly Version MinimumNetworkService = new(6, 4, 8);

    /// <summary>
    /// Why background collection cannot be recording app traffic, or null when its installed parts can.
    /// </summary>
    public static string? FindRecordingIssue()
    {
        var network = ProtectedServiceEndpoints.Network;
        return FindRecordingIssue(File.Exists(ProtectedServiceEndpoints.Collection.InstalledServiceExecutable),
            File.Exists(network.InstalledServiceExecutable), () => network.IsInstalledOlderThan(MinimumNetworkService));
    }

    internal static string? FindRecordingIssue(bool collectorInstalled, bool networkInstalled, Func<bool> networkOutdated)
    {
        return !collectorInstalled ? "backgroundCollectionNotInstalled" :
            !networkInstalled ? "networkServiceNotInstalled" :
            networkOutdated() ? "networkServiceUpdateRequired" : null;
    }

    /// <summary>Reads the <paramref name="hours"/> UTC hours ending with the current one.</summary>
    public static async Task<BackgroundAppTrafficResult> ReadAsync(int hours, DateTimeOffset nowUtc,
        CancellationToken token, string? directory = null, string? ownSid = null)
    {
        if (hours is < 1 or > 168) throw new ArgumentOutOfRangeException(nameof(hours));
        directory ??= BackgroundCollection.DataDirectory;
        ownSid ??= WindowsIdentity.GetCurrent().User?.Value;
        var until = nowUtc.ToUniversalTime();
        var since = new DateTimeOffset(until.UtcTicks - until.UtcTicks % TimeSpan.TicksPerHour, TimeSpan.Zero)
            .AddHours(1 - hours);
        var ownName = BackgroundCollection.IsUserAccount(ownSid) ? BackgroundCollection.AppTrafficFileName(ownSid) : null;
        var names = Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "app-traffic-*.json.gz").Select(Path.GetFileName).OfType<string>()
                .Where(name => BackgroundCollection.IsAppTrafficFile(name) && !name.EndsWith(".tmp", StringComparison.Ordinal))
                .ToArray()
            : [];

        var periods = new List<AppTrafficPeriod>();
        int unreadable = 0, damaged = 0;
        var ownRecorded = false;
        foreach (var name in names)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var archive = await AppTrafficArchive.LoadAsync(Path.Combine(directory, name),
                    ProcessIdentityPolicy.Windows.Comparer, token).ConfigureAwait(false);
                periods.Add(archive.Query(since, until.AddTicks(1)));
                ownRecorded |= string.Equals(name, ownName, StringComparison.OrdinalIgnoreCase);
            }
            catch (UnauthorizedAccessException) { unreadable++; }
            catch (FileNotFoundException) { }
            catch (Exception error) when (error is InvalidDataException or IOException) { damaged++; }
        }

        return new BackgroundAppTrafficResult(Merge(periods), since, until, ownRecorded, periods.Count, unreadable,
            damaged);
    }

    // Files share one collector timeline, so coverage is the widest file's, while app totals add up.
    private static AppTrafficPeriod Merge(IReadOnlyList<AppTrafficPeriod> periods)
    {
        return new AppTrafficPeriod(MergeApps(periods.SelectMany(period => period.Apps)),
            periods.Select(period => period.ObservedSeconds).DefaultIfEmpty().Max(),
            periods.Select(period => period.Hours).DefaultIfEmpty().Max(),
            periods.Select(period => period.IncompleteHours).DefaultIfEmpty().Max(),
            periods.Select(period => period.FirstHourUtc).Min(),
            periods.Select(period => period.LastHourUtc).Max())
        {
            Timeline = periods.Count == 1
                ? periods[0].Timeline
                : periods.SelectMany(period => period.Timeline).GroupBy(hour => hour.StartUtc)
                    .OrderBy(group => group.Key)
                    .Select(group => new AppTrafficHour(group.Key, group.Max(hour => hour.ObservedSeconds),
                        group.Any(hour => hour.Incomplete), MergeApps(group.SelectMany(hour => hour.Apps)))).ToArray()
        };
    }

    private static AppTrafficApp[] MergeApps(IEnumerable<AppTrafficApp> source)
    {
        var apps = new Dictionary<string, AppTrafficApp>(ProcessIdentityPolicy.Windows.Comparer);
        foreach (var app in source)
            apps[app.Key] = apps.TryGetValue(app.Key, out var total)
                ? total with
                {
                    ReceivedBytes = Saturating(total.ReceivedBytes, app.ReceivedBytes),
                    SentBytes = Saturating(total.SentBytes, app.SentBytes)
                }
                : app;
        return apps.Values.OrderByDescending(app => Saturating(app.ReceivedBytes, app.SentBytes))
            .ThenBy(app => app.Key, StringComparer.Ordinal).ToArray();
    }

    private static long Saturating(long left, long right) => left > long.MaxValue - right ? long.MaxValue : left + right;
}
