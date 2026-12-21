using System.IO.Compression;
using System.Text.Json;

namespace MonCore.Monitoring;

/// <summary>Bytes one app received and sent in a retained hour. <see cref="Key"/> is the image path, or empty when unknown.</summary>
public sealed record AppTrafficApp(string Key, string Name, long ReceivedBytes, long SentBytes);

/// <summary>One UTC hour of observed app traffic. Unobserved time is absent, never zero.</summary>
public sealed record AppTrafficHour(DateTimeOffset StartUtc, double ObservedSeconds, bool Incomplete, AppTrafficApp[] Apps);

public sealed record AppTrafficArchiveState(int SchemaVersion, AppTrafficHour[] Hours);

/// <summary>Per-app totals over a queried range, with how much of it was observed.</summary>
public sealed record AppTrafficPeriod(IReadOnlyList<AppTrafficApp> Apps, double ObservedSeconds, int Hours,
    int IncompleteHours, DateTimeOffset? FirstHourUtc, DateTimeOffset? LastHourUtc);

/// <summary>
/// Seven days of hourly per-app network totals. Each hour keeps its 100 busiest apps and folds the rest into
/// <see cref="OtherAppsKey"/>, so the file stays bounded however many processes use the network.
/// </summary>
public sealed class AppTrafficArchive
{
    public const int RetainedHours = 7 * 24 + 1;
    public const int AppsPerHour = 100;
    public const string OtherAppsKey = UsageLedger.OtherAppsKey;
    public const long MaximumFileBytes = 16 * 1024 * 1024;
    private const long MaximumDecodedBytes = 64 * 1024 * 1024;
    private const int MaximumKeyLength = 1024;
    private const int MaximumNameLength = 260;
    // An open hour folds new apps into Other beyond this, before the top-100 trim at snapshot.
    private const int MaximumOpenApps = 4096;
    private readonly SortedDictionary<long, OpenHour> _hours = [];
    private readonly IEqualityComparer<string> _keys;

    public AppTrafficArchive(IEqualityComparer<string>? keyComparer = null)
    {
        _keys = keyComparer ?? StringComparer.Ordinal;
    }

    /// <summary>Adds one observed interval ending at <paramref name="endUtc"/>.</summary>
    /// <remarks>shortcut: the whole interval counts toward the hour it ends in; split at hour boundaries if intervals grow past a few seconds.</remarks>
    public void Add(DateTimeOffset endUtc, double seconds, bool incomplete, IEnumerable<AppTrafficApp> apps)
    {
        ArgumentNullException.ThrowIfNull(apps);
        if (!double.IsFinite(seconds) || seconds is <= 0 or > 60) return;
        var hour = Hour(endUtc.ToUniversalTime().AddTicks(-1));
        if (!_hours.TryGetValue(hour, out var open)) _hours.Add(hour, open = new OpenHour(_keys));
        open.ObservedSeconds = Math.Min(3600, open.ObservedSeconds + seconds);
        open.Incomplete |= incomplete;
        foreach (var app in apps)
            if (app is { ReceivedBytes: >= 0, SentBytes: >= 0 } && (app.ReceivedBytes | app.SentBytes) != 0)
                open.Add(Truncate(app.Key, MaximumKeyLength), Truncate(app.Name, MaximumNameLength), app.ReceivedBytes,
                    app.SentBytes);
        Prune(hour);
    }

    /// <summary>Marks the hour containing <paramref name="atUtc"/> incomplete, for example after lost counters.</summary>
    public void MarkIncomplete(DateTimeOffset atUtc)
    {
        var hour = Hour(atUtc.ToUniversalTime());
        if (_hours.TryGetValue(hour, out var open)) open.Incomplete = true;
    }

    public AppTrafficArchiveState Snapshot() =>
        new(1, _hours.Select(pair => pair.Value.Freeze(new DateTimeOffset(pair.Key, TimeSpan.Zero))).ToArray());

    /// <summary>Sums the retained hours that start in [<paramref name="startUtc"/>, <paramref name="endUtc"/>).</summary>
    public AppTrafficPeriod Query(DateTimeOffset startUtc, DateTimeOffset endUtc)
    {
        var start = Hour(startUtc.ToUniversalTime());
        var end = endUtc.ToUniversalTime().UtcTicks;
        var totals = new Dictionary<string, (string Name, long Received, long Sent)>(_keys);
        double observed = 0;
        int hours = 0, incomplete = 0;
        DateTimeOffset? first = null, last = null;
        foreach (var (key, open) in _hours)
        {
            if (key < start || key >= end) continue;
            var frozen = open.Freeze(new DateTimeOffset(key, TimeSpan.Zero));
            observed += frozen.ObservedSeconds;
            hours++;
            if (frozen.Incomplete) incomplete++;
            first ??= frozen.StartUtc;
            last = frozen.StartUtc;
            foreach (var app in frozen.Apps)
            {
                if (!totals.TryGetValue(app.Key, out var total)) total = (app.Name, 0, 0);
                totals[app.Key] = (app.Name, Add(total.Received, app.ReceivedBytes), Add(total.Sent, app.SentBytes));
            }
        }

        var apps = totals.Select(pair => new AppTrafficApp(pair.Key, pair.Value.Name, pair.Value.Received, pair.Value.Sent))
            .OrderByDescending(app => Add(app.ReceivedBytes, app.SentBytes)).ThenBy(app => app.Key, StringComparer.Ordinal)
            .ToArray();
        return new AppTrafficPeriod(apps, observed, hours, incomplete, first, last);
    }

    public static AppTrafficArchive Restore(AppTrafficArchiveState state, IEqualityComparer<string>? keyComparer = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state is not { SchemaVersion: 1, Hours: { Length: <= RetainedHours } hours })
            throw new InvalidDataException("Invalid app traffic archive.");
        var archive = new AppTrafficArchive(keyComparer);
        var prior = long.MinValue;
        foreach (var hour in hours)
        {
            if (hour is not { Apps: { Length: <= AppsPerHour + 1 } apps } || hour.StartUtc.Offset != TimeSpan.Zero ||
                hour.StartUtc.UtcTicks % TimeSpan.TicksPerHour != 0 || hour.StartUtc.UtcTicks <= prior ||
                !double.IsFinite(hour.ObservedSeconds) || hour.ObservedSeconds is < 0 or > 3600)
                throw new InvalidDataException("Invalid app traffic hour.");
            prior = hour.StartUtc.UtcTicks;
            var open = new OpenHour(archive._keys) { ObservedSeconds = hour.ObservedSeconds, Incomplete = hour.Incomplete };
            foreach (var app in apps)
            {
                if (app is not { Key.Length: <= MaximumKeyLength, Name.Length: <= MaximumNameLength,
                        ReceivedBytes: >= 0, SentBytes: >= 0 } || open.Contains(app.Key))
                    throw new InvalidDataException("Invalid app traffic total.");
                open.Add(app.Key, app.Name, app.ReceivedBytes, app.SentBytes);
            }

            archive._hours.Add(prior, open);
        }

        return archive;
    }

    public static async Task<AppTrafficArchive> LoadAsync(string path, IEqualityComparer<string>? keyComparer = null,
        CancellationToken token = default)
    {
        if (!File.Exists(path)) return new AppTrafficArchive(keyComparer);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            4096, FileOptions.Asynchronous);
        if (file.Length is <= 0 or > MaximumFileBytes) throw new InvalidDataException("Invalid app traffic archive size.");
        await using var compressed = new GZipStream(file, CompressionMode.Decompress);
        await using var decoded = new BoundedStream(compressed, MaximumDecodedBytes,
            "App traffic archive expands beyond its size limit.");
        try
        {
            var state = await JsonSerializer.DeserializeAsync<AppTrafficArchiveState>(decoded, cancellationToken: token)
                .ConfigureAwait(false);
            return Restore(state ?? throw new InvalidDataException("Missing app traffic archive."), keyComparer);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Invalid app traffic archive.", error);
        }
    }

    /// <param name="create">Creates the temporary file, so a caller can set its permissions when it is created.</param>
    public static Task SaveAsync(string path, AppTrafficArchiveState state, Func<string, FileStream>? create = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        _ = Restore(state);
        return AtomicFile.WriteAsync(path, async file =>
        {
            await using (var compressed = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true))
            await using (var budget = new BoundedStream(compressed, MaximumDecodedBytes,
                             "App traffic archive exceeds its size limit."))
                await JsonSerializer.SerializeAsync(budget, state, cancellationToken: token).ConfigureAwait(false);
            if (file.Length > MaximumFileBytes) throw new InvalidDataException("App traffic archive exceeds its file size limit.");
        }, token, create);
    }

    private void Prune(long latestHour)
    {
        var oldest = latestHour - (RetainedHours - 1) * TimeSpan.TicksPerHour;
        while (_hours.Count > 0 && (_hours.First().Key < oldest || _hours.Count > RetainedHours))
            _hours.Remove(_hours.First().Key);
    }

    private static long Hour(DateTimeOffset utc) => utc.UtcTicks - utc.UtcTicks % TimeSpan.TicksPerHour;

    private static string Truncate(string? value, int length) =>
        value is null ? "" : value.Length <= length ? value : value[..length];

    private static long Add(long left, long right) => left > long.MaxValue - right ? long.MaxValue : left + right;

    private sealed class OpenHour(IEqualityComparer<string> keys)
    {
        private readonly Dictionary<string, (string Name, long Received, long Sent)> _apps = new(keys);
        internal double ObservedSeconds { get; set; }
        internal bool Incomplete { get; set; }

        internal bool Contains(string key) => _apps.ContainsKey(key);

        internal void Add(string key, string name, long received, long sent)
        {
            if (!_apps.ContainsKey(key) && _apps.Count >= MaximumOpenApps) (key, name) = (OtherAppsKey, "");
            if (!_apps.TryGetValue(key, out var total)) total = (name, 0, 0);
            _apps[key] = (total.Name.Length > 0 ? total.Name : name, AppTrafficArchive.Add(total.Received, received),
                AppTrafficArchive.Add(total.Sent, sent));
        }

        internal AppTrafficHour Freeze(DateTimeOffset start)
        {
            var ranked = _apps.Where(pair => pair.Key != OtherAppsKey)
                .OrderByDescending(pair => AppTrafficArchive.Add(pair.Value.Received, pair.Value.Sent))
                .ThenBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
            var kept = ranked.Take(AppsPerHour)
                .Select(pair => new AppTrafficApp(pair.Key, pair.Value.Name, pair.Value.Received, pair.Value.Sent));
            long otherReceived = 0, otherSent = 0;
            if (_apps.TryGetValue(OtherAppsKey, out var other)) (otherReceived, otherSent) = (other.Received, other.Sent);
            foreach (var pair in ranked.Skip(AppsPerHour))
            {
                otherReceived = AppTrafficArchive.Add(otherReceived, pair.Value.Received);
                otherSent = AppTrafficArchive.Add(otherSent, pair.Value.Sent);
            }

            var apps = (otherReceived | otherSent) == 0
                ? kept.ToArray()
                : kept.Append(new AppTrafficApp(OtherAppsKey, "", otherReceived, otherSent)).ToArray();
            return new AppTrafficHour(start, ObservedSeconds, Incomplete, apps);
        }
    }
}
