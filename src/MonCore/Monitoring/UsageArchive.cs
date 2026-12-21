using System.Text.Json;

namespace MonCore.Monitoring;

public sealed record UsageArchiveDay(DateOnly Day, UsageLedgerState Totals, double ObservedSeconds);

public sealed record UsageArchiveState(int SchemaVersion, string TimeZoneId, UsageArchiveDay[] Days)
{
    public string IdentityPolicyId { get; init; } = ProcessIdentityPolicy.Windows.Id;
    public string? LifetimeEpoch { get; init; }
}

/// <summary>35 local calendar days of observed usage; missing monitoring time is never filled in.</summary>
public sealed class UsageArchive
{
    public const int RetainedDays = 35;
    public const long MaximumFileBytes = 32 * 1024 * 1024;
    private readonly SortedDictionary<DateOnly, (UsageLedger Ledger, double Seconds)> _days = [];
    // Past days rarely change, so a view of them is summed once instead of on every refresh.
    private (DateOnly First, DateOnly Last, UsagePeriod Period, double ObservedSeconds)? _cachedQuery;
    private readonly TimeZoneInfo _zone;
    private readonly ProcessIdentityPolicy _identityPolicy;
    private readonly string? _lifetimeEpoch;
    public string TimeZoneId => _zone.Id;

    /// <summary>The first and last retained calendar dates, or two nulls when empty.</summary>
    public (DateOnly? First, DateOnly? Last) RetainedDates =>
        _days.Count == 0 ? (null, null) : (_days.Keys.First(), _days.Keys.Last());

    public UsageArchive(TimeZoneInfo? zone = null, ProcessIdentityPolicy? identityPolicy = null, string? lifetimeEpoch = null)
    {
        _zone = zone ?? TimeZoneInfo.Local;
        _identityPolicy = identityPolicy ?? ProcessIdentityPolicy.Windows;
        if (!ValidEpoch(lifetimeEpoch)) throw new ArgumentException("Invalid lifetime epoch.", nameof(lifetimeEpoch));
        _lifetimeEpoch = lifetimeEpoch;
    }

    /// <summary>The archive's calendar date for an instant, independent of the computer's current time zone.</summary>
    public DateOnly CalendarDate(DateTimeOffset instant)
    {
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, _zone).DateTime);
    }

    public void Add(MonitorSample sample)
    {
        if (!UsageLedger.IsValid(sample) || !double.IsFinite(sample.IntervalSeconds) ||
            sample.IntervalSeconds is <= 0 or > 60) return;
        var end = sample.Timestamp.ToUniversalTime();
        var start = end.AddSeconds(-sample.IntervalSeconds);
        AccumulateInterval(sample, start, end);
        Prune(end);
    }

    private void AccumulateInterval(MonitorSample sample, DateTimeOffset start, DateTimeOffset end)
    {
        while (start < end)
        {
            var date = CalendarDate(start);
            var boundary = DayStart(date.AddDays(1)).ToUniversalTime();
            var until = boundary < end ? boundary : end;
            var seconds = (until - start).TotalSeconds;
            if (seconds <= 0) break;
            AccumulateDay(sample, date, start, until, seconds);
            start = until;
        }
    }

    private void AccumulateDay(MonitorSample sample, DateOnly date, DateTimeOffset start, DateTimeOffset until,
        double seconds)
    {
        if (_cachedQuery is { } cached && date >= cached.First && date <= cached.Last) _cachedQuery = null;
        if (!_days.TryGetValue(date, out var day)) day = (new UsageLedger(start, _identityPolicy), 0);
        day.Ledger.Add(sample with
        {
            Timestamp = until, IntervalSeconds = seconds,
            IntervalCpuTicks = (long)Math.Round(sample.IntervalCpuTicks * seconds / sample.IntervalSeconds)
        });
        _days[date] = (day.Ledger, day.Seconds + seconds);
    }

    private void Prune(DateTimeOffset end)
    {
        var oldest = CalendarDate(end).AddDays(1 - RetainedDays);
        var count = _days.Count;
        foreach (var date in _days.Keys.TakeWhile(d => d < oldest).ToArray()) _days.Remove(date);
        while (_days.Count > RetainedDays) _days.Remove(_days.Keys.First());
        if (_days.Count != count) _cachedQuery = null;
    }

    public (UsagePeriod Period, double ObservedSeconds) Query(DateOnly first, DateOnly last)
    {
        if (_cachedQuery is { } cached && cached.First == first && cached.Last == last)
            return (cached.Period, cached.ObservedSeconds);
        var result = Compute(first, last);
        _cachedQuery = (first, last, result.Period, result.ObservedSeconds);
        return result;
    }

    private (UsagePeriod Period, double ObservedSeconds) Compute(DateOnly first, DateOnly last)
    {
        var days = _days.Where(p => p.Key >= first && p.Key <= last).Select(p => p.Value).ToArray();
        var apps = days.SelectMany(d => d.Ledger.Apps).GroupBy(a => a.Key, _identityPolicy.Comparer)
            .Select(group =>
            {
                var latest = group.Last();
                var gpu = group.Where(a => a.GpuSeconds is not null).ToArray();
                return latest with
                {
                    CpuTicks = (long)Math.Min(long.MaxValue, group.Sum(a => (double)a.CpuTicks)),
                    IoBytes = group.Sum(a => a.IoBytes),
                    GpuSeconds = gpu.Length == 0 ? null : gpu.Sum(a => a.GpuSeconds!.Value),
                    Lifetimes = group.Sum(a => a.Lifetimes), Running = 0,
                    LastActive = group.OrderByDescending(a => a.LastActive?.Timestamp).First().LastActive
                };
            }).ToArray();
        var since = DayStart(first);
        var latestTime = DayStart(last.AddDays(1));
        return (new UsagePeriod(apps, days.Sum(d => d.Ledger.MachineBusyTicks),
            days.Sum(d => d.Ledger.NotAttributedCpuTicks),
            since, latestTime, false) { Archived = true }, days.Sum(d => d.Seconds));
    }

    private DateTimeOffset DayStart(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (_zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = _zone.IsAmbiguousTime(local)
            ? _zone.GetAmbiguousTimeOffsets(local).Max()
            : _zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    public UsageArchiveState Export()
    {
        return new UsageArchiveState(1, _zone.Id,
            _days.Select(p => new UsageArchiveDay(p.Key, p.Value.Ledger.Export(), p.Value.Seconds)).ToArray())
        { IdentityPolicyId = _identityPolicy.Id, LifetimeEpoch = _lifetimeEpoch };
    }

    public static UsageArchive Restore(UsageArchiveState state, ProcessIdentityPolicy? identityPolicy = null, string? lifetimeEpoch = null)
    {
        Validate(state);
        var policy = identityPolicy ?? ProcessIdentityPolicy.Windows;
        if (state.IdentityPolicyId != policy.Id) throw new InvalidDataException("Usage identity policy mismatch.");
        var archive = new UsageArchive(TimeZoneInfo.FindSystemTimeZoneById(state.TimeZoneId), policy, lifetimeEpoch ?? state.LifetimeEpoch);
        var changedEpoch = lifetimeEpoch is not null && lifetimeEpoch != state.LifetimeEpoch;
        foreach (var day in state.Days)
        {
            var ledger = new UsageLedger(day.Totals.Since, policy);
            ledger.Restore(changedEpoch ? day.Totals with { Lifetimes = [] } : day.Totals);
            archive._days.Add(day.Day, (ledger, day.ObservedSeconds));
        }

        return archive;
    }

    private static void Validate(UsageArchiveState state)
    {
        if (state.SchemaVersion != 1 || !ValidDates(state.Days) || !ValidEpoch(state.LifetimeEpoch))
            throw new InvalidDataException("Invalid usage archive.");
        var policy = state.IdentityPolicyId == ProcessIdentityPolicy.Windows.Id ? ProcessIdentityPolicy.Windows
            : state.IdentityPolicyId == ProcessIdentityPolicy.ExactPaths.Id ? ProcessIdentityPolicy.ExactPaths
            : throw new InvalidDataException("Unknown usage identity policy.");
        foreach (var day in state.Days)
            ValidateDay(day, policy);
    }

    private static bool ValidEpoch(string? epoch) => epoch is null || epoch.Length is > 0 and <= 256 && !epoch.Any(char.IsControl);

    private static bool ValidDates(UsageArchiveDay[]? days)
    {
        return days is { Length: <= RetainedDays } &&
               !days.Any(day => day is null) && days.Select(day => day.Day).Distinct().Count() == days.Length;
    }

    private static void ValidateDay(UsageArchiveDay day, ProcessIdentityPolicy policy)
    {
        ValidateDayMetadata(day);
        var totals = day.Totals;
        if (totals.Apps.Any(a => !ValidApp(a)) ||
            totals.Apps.Select(a => a.Key).Distinct(policy.Comparer).Count() !=
            totals.Apps.Count ||
            totals.IdentityPolicyId != policy.Id ||
            totals.Lifetimes.Any(l =>
                l.ProcessId < 0 || l.CreationTicks < 0 || l.Absences < 0 || (uint)l.App >= (uint)totals.Apps.Count))
            throw new InvalidDataException("Invalid usage totals.");
    }

    private static void ValidateDayMetadata(UsageArchiveDay day)
    {
        var totals = day.Totals;
        if (!ValidTotal(day.ObservedSeconds, 1e9) || !ValidDayTotals(totals))
            throw new InvalidDataException("Invalid usage totals.");
    }

    private static bool ValidDayTotals(UsageLedgerState? totals)
    {
        return totals?.Apps is not null && totals.Lifetimes is not null &&
               totals.Apps.Count <= UsageLedger.MaxApps + 1 && totals.Lifetimes.Count <= 100_000 &&
               ValidTotal(totals.MachineBusyTicks, 1e17) && ValidTotal(totals.AttributedTicks, 1e17);
    }

    private static bool ValidApp(UsageAppState app)
    {
        return app is not null && ValidAppIdentity(app) && ValidAppTotals(app);
    }

    private static bool ValidAppIdentity(UsageAppState app)
    {
        return !string.IsNullOrEmpty(app.Key) && app.Key.Length <= 4096 &&
               ValidMetadataText(app.Name) && ValidMetadataText(app.ImagePath) &&
               ValidMetadataText(app.AppName) && ValidMetadataText(app.Publisher);
    }

    private static bool ValidMetadataText(string? value)
    {
        return value is { Length: <= 4096 };
    }

    private static bool ValidAppTotals(UsageAppState app)
    {
        return ValidTotal(app.CpuTicks, 1e17) && ValidTotal(app.IoBytes, 1e24) &&
               app.Lifetimes is >= 0 and <= 60_000_000 &&
               !(app.GpuSeconds is { } gpu && !ValidTotal(gpu, 1e10));
    }

    private static bool ValidTotal(double value, double maximum)
    {
        return double.IsFinite(value) && value >= 0 && value <= maximum;
    }

    public static Task<UsageArchive> LoadAsync(string path, CancellationToken token = default)
    {
        return LoadAsync(path, false, token);
    }

    public static async Task<UsageArchive> LoadAsync(string path, bool requireExisting, CancellationToken token,
        ProcessIdentityPolicy? identityPolicy = null, string? lifetimeEpoch = null)
    {
        if (!requireExisting && !File.Exists(path)) return new UsageArchive(identityPolicy: identityPolicy, lifetimeEpoch: lifetimeEpoch);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            4096, FileOptions.Asynchronous);
        if (stream.Length > MaximumFileBytes) throw new InvalidDataException("Usage archive is too large.");
        return Restore(await JsonSerializer.DeserializeAsync<UsageArchiveState>(stream, cancellationToken: token)
                       ?? throw new InvalidDataException("Empty usage archive."), identityPolicy, lifetimeEpoch);
    }

    public static async Task SaveAsync(string path, UsageArchiveState state, CancellationToken token = default)
    {
        Validate(state);
        var days = EncodeNewestDays(state, token);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             4096, FileOptions.Asynchronous))
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteNumber(nameof(state.SchemaVersion), state.SchemaVersion);
                writer.WriteString(nameof(state.TimeZoneId), state.TimeZoneId);
                writer.WriteString(nameof(state.IdentityPolicyId), state.IdentityPolicyId);
                if (state.LifetimeEpoch is not null) writer.WriteString(nameof(state.LifetimeEpoch), state.LifetimeEpoch);
                writer.WriteStartArray(nameof(state.Days));
                while (days.TryPop(out var day))
                {
                    writer.WriteRawValue(day, true);
                    await writer.FlushAsync(token);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                await writer.FlushAsync(token);
                stream.Flush(true); // A renamed file must not be empty or cut short after a power loss.
            }

            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static Stack<byte[]> EncodeNewestDays(UsageArchiveState state, CancellationToken token)
    {
        // Count the JSON envelope and the exact encoded size of each complete day, including separators.
        var remaining = MaximumFileBytes - JsonSerializer.SerializeToUtf8Bytes(state with { Days = [] }).Length;
        var days = new Stack<byte[]>(state.Days.Length);
        foreach (var day in state.Days.OrderByDescending(day => day.Day))
        {
            token.ThrowIfCancellationRequested();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(day);
            var size = bytes.LongLength + (days.Count == 0 ? 0 : 1);
            if (size > remaining) break;
            remaining -= size;
            days.Push(bytes);
        }

        if (days.Count == 0 && state.Days.Length != 0)
            throw new InvalidDataException("Newest usage day exceeds the archive size limit.");
        return days;
    }
}