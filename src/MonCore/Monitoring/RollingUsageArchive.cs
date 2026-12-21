using System.IO.Compression;
using System.Text.Json;

namespace MonCore.Monitoring;

/// <summary>One day of UTC minute rollups, independent of the detailed capture history.</summary>
public sealed class RollingUsageArchive
{
    private const int RetainedMinutes = 24 * 60;
    private const int MaxAppsPerMinute = 512;
    private const long DecodedBytes = 128 * 1024 * 1024;
    private const long FileBytes = 32 * 1024 * 1024;
    private readonly SortedDictionary<DateTimeOffset, Minute> _minutes = [];
    private DateTimeOffset? _through;
    private bool _waitForSavedEnd;

    public sealed record Total(string Key, string Name, string AppName, long CpuTicks, double IoBytes, double? GpuSeconds);
    public sealed record Minute(DateTimeOffset Start, double ObservedSeconds, bool Limited, Total[] Apps);
    public sealed record State(int Version, DateTimeOffset? Through, Minute[] Minutes);

    public static DateTimeOffset CompletedMinuteEnd(DateTimeOffset time) =>
        new(time.UtcTicks - time.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);

    public void Capture(UsageHistory history, DateTimeOffset now)
    {
        if (history.OldestTimestamp is not { } oldest || history.LatestTimestamp is not { } latest) return;
        var clockEnd = CompletedMinuteEnd(now);
        // A clock behind a loaded archive cannot be trusted over it: wait instead of deleting saved minutes.
        if (_waitForSavedEnd)
        {
            if (_through > clockEnd) return;
            _waitForSavedEnd = false;
        }

        var end = CompletedMinuteEnd(latest < now ? latest : now);
        var start = CompletedMinuteEnd(oldest);
        var cutoff = clockEnd.AddMinutes(-RetainedMinutes);
        while (_minutes.Count > 0 && _minutes.First().Key < cutoff) _minutes.Remove(_minutes.First().Key);
        if (_through > clockEnd)
        {
            while (_minutes.Count > 0 && _minutes.Last().Key >= clockEnd) _minutes.Remove(_minutes.Last().Key);
            _through = clockEnd;
        }
        if (start < cutoff) start = cutoff;
        if (_through is { } through && start < through) start = through;
        if (start >= end) return;

        for (var minute = start; minute < end; minute = minute.AddMinutes(1))
        {
            if (history.RollUpMinute(minute) is not { } rollup) continue;
            var apps = rollup.Period.Apps
                .Where(app => app.Key != UsageLedger.OtherAppsKey && (app.CpuTicks > 0 || app.IoBytes > 0 || app.GpuSeconds > 0))
                .ToArray();
            var limited = !rollup.CpuComplete || apps.Length > MaxAppsPerMinute ||
                rollup.Period.Apps.Any(app => app.Key == UsageLedger.OtherAppsKey);
            _minutes[minute] = new(minute, rollup.ObservedSeconds, limited,
                SelectApps(apps).Select(app => new Total(app.Key, app.Name, app.AppName, app.CpuTicks,
                    app.IoBytes, app.GpuSeconds)).ToArray());
        }
        _through = end;
    }

    private static AppUsage[] SelectApps(AppUsage[] apps)
    {
        if (apps.Length <= MaxAppsPerMinute) return apps;
        // Preserve leading consumers of all three metrics rather than favoring enumeration order or one unit.
        AppUsage[][] ranked =
        [
            apps.Where(app => app.CpuTicks > 0).OrderByDescending(app => app.CpuTicks).ToArray(),
            apps.Where(app => app.IoBytes > 0).OrderByDescending(app => app.IoBytes).ToArray(),
            apps.Where(app => app.GpuSeconds > 0).OrderByDescending(app => app.GpuSeconds).ToArray()
        ];
        var selected = new List<AppUsage>(MaxAppsPerMinute);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var rank = 0; selected.Count < MaxAppsPerMinute; rank++)
        {
            foreach (var metric in ranked)
            {
                if (rank >= metric.Length || !keys.Add(metric[rank].Key)) continue;
                selected.Add(metric[rank]);
                if (selected.Count == MaxAppsPerMinute) break;
            }
        }
        return selected.ToArray();
    }

    public UsagePeriod? Query(DateTimeOffset now) => Query(now, RetainedMinutes);

    public UsagePeriod? Query(DateTimeOffset now, int minutesRequested)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minutesRequested, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minutesRequested, RetainedMinutes);
        var end = CompletedMinuteEnd(now);
        var start = end.AddMinutes(-minutesRequested);
        var totals = new Dictionary<string, (Total Last, double CpuTicks, double IoBytes, double GpuSeconds, bool HasGpu)>(
            StringComparer.OrdinalIgnoreCase);
        var minuteCount = 0;
        var complete = true;
        var observedSeconds = 0d;
        var since = default(DateTimeOffset);
        var latest = default(DateTimeOffset);
        foreach (var minute in _minutes.Values)
        {
            if (minute.Start < start || minute.Start >= end) continue;
            if (minuteCount++ == 0) since = minute.Start;
            latest = minute.Start.AddMinutes(1);
            complete &= minute.ObservedSeconds >= 59.999 && !minute.Limited;
            observedSeconds += minute.ObservedSeconds;
            foreach (var app in minute.Apps)
            {
                totals.TryGetValue(app.Key, out var total);
                totals[app.Key] = (app, total.CpuTicks + app.CpuTicks, total.IoBytes + app.IoBytes,
                    total.GpuSeconds + app.GpuSeconds.GetValueOrDefault(), total.HasGpu || app.GpuSeconds.HasValue);
            }
        }

        if (minuteCount == 0) return null;
        var apps = totals.Select(pair =>
        {
            var total = pair.Value;
            return new AppUsage(pair.Key, total.Last.Name, "", total.Last.AppName, "",
                (long)Math.Min(long.MaxValue, total.CpuTicks), total.IoBytes,
                total.HasGpu ? total.GpuSeconds : null, 0, 0, false, null);
        }).ToArray();
        return new UsagePeriod(apps, 0, 0, since, latest, minuteCount == minutesRequested && complete)
        {
            ObservedSeconds = observedSeconds
        };
    }

    public State Export() => new(1, _through, _minutes.Values.ToArray());

    public static async Task<RollingUsageArchive> LoadAsync(string path, CancellationToken token)
    {
        var result = new RollingUsageArchive();
        if (!File.Exists(path)) return result;
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            4096, FileOptions.Asynchronous);
        if (file.Length is <= 0 or > FileBytes) throw new InvalidDataException("Invalid rolling usage archive size.");
        await using var compressed = new GZipStream(file, CompressionMode.Decompress);
        await using var decoded = new BoundedStream(compressed, DecodedBytes,
            "Rolling usage archive expands beyond its size limit.");
        var state = await JsonSerializer.DeserializeAsync<State>(decoded, cancellationToken: token).ConfigureAwait(false);
        if (state is not { Version: 1, Minutes.Length: <= RetainedMinutes } ||
            state.Through is { } through && (through != CompletedMinuteEnd(through) || through.UtcTicks < TimeSpan.TicksPerDay))
            throw new InvalidDataException("Invalid rolling usage archive.");

        foreach (var minute in state.Minutes)
        {
            if (minute is null || state.Through is not { } end || minute.Start < end.AddDays(-1) || minute.Start >= end ||
                minute.Start != CompletedMinuteEnd(minute.Start) || minute.ObservedSeconds is not (> 0 and <= 60) ||
                minute.Apps is not { Length: <= MaxAppsPerMinute } || minute.Apps.Any(app => !Valid(app)) ||
                !result._minutes.TryAdd(minute.Start, minute))
                throw new InvalidDataException("Invalid rolling usage minute.");
        }
        result._through = state.Through;
        result._waitForSavedEnd = true;
        return result;
    }

    private static bool Valid(Total? app) => app is { Key.Length: > 0 and <= 4096, Name.Length: <= 4096,
        AppName.Length: <= 4096, CpuTicks: >= 0 } &&
        double.IsFinite(app.IoBytes) && app.IoBytes >= 0 &&
        (app.GpuSeconds is null || double.IsFinite(app.GpuSeconds.Value) && app.GpuSeconds.Value >= 0);

    public static async Task SaveAsync(string path, State state)
    {
        await AtomicFile.WriteAsync(path, async file =>
        {
            await using (var compressed = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true))
            using (var budget = new BoundedStream(compressed, DecodedBytes, "Rolling usage archive exceeds its size limit."))
                await JsonSerializer.SerializeAsync(budget, state).ConfigureAwait(false);
            if (file.Length > FileBytes) throw new InvalidDataException("Rolling usage archive exceeds its file size limit.");
        }).ConfigureAwait(false);
    }
}
