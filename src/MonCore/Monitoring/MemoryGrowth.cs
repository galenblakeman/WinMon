using System.Text.Json;

namespace MonCore.Monitoring;

/// <summary>A running process whose private memory kept climbing.</summary>
/// <param name="FromBytes">Typical hourly low in the first third of the period.</param>
/// <param name="ToBytes">Typical hourly low in the last third.</param>
/// <param name="Hours">Clock hours between the middles of those thirds.</param>
public sealed record MemoryGrower(int ProcessId, string Name, string AppName, long FromBytes, long ToBytes, int Hours)
{
    public long GrowthBytes => ToBytes - FromBytes;
}

/// <summary>Finds slow memory growth from the lowest private memory each running process had in each hour.</summary>
/// <remarks>
/// The hourly low ignores peaks that are freed again, such as garbage collection. Only running processes are kept,
/// because exiting returns the memory. See docs/design/MEMORY-GROWTH.md.
/// </remarks>
public sealed class MemoryGrowth
{
    public const int RetainedHours = 7 * 24;
    public const int MinimumHours = 12;
    public const long MinimumGrowthBytes = 100 * 1024 * 1024;
    private const double MinimumGrowthRatio = 0.25;
    private const int RecentHours = 24;
    private const int MaxProcesses = 4096;
    private const int RetireAfterAbsences = 5;
    private const long FileBytes = 32 * 1024 * 1024;
    private const long DecodedBytes = 128 * 1024 * 1024;
    private static readonly TimeSpan ObservationInterval = TimeSpan.FromMinutes(1);

    private readonly Dictionary<ProcessLifetimeIdentity, Tracked> _processes = [];
    private DateTimeOffset? _observed;
    private MemoryGrower[]? _growers;

    /// <summary>The lowest private memory seen in one hour, numbered from the Unix epoch.</summary>
    public readonly record struct HourlyLow(int Hour, long Bytes);

    public sealed record SavedProcess(int ProcessId, long StartToken, ProcessLifetimeDomain Domain, string Name,
        string AppName, HourlyLow[] Hours);

    public sealed record State(int Version, SavedProcess[] Processes);

    /// <summary>Processes that kept growing, largest growth first. The hour in progress is not counted yet.</summary>
    public IReadOnlyList<MemoryGrower> Growers => _growers ??=
    [
        // A restored process may have exited while WinMon was closed.
        .. _processes.Where(pair => pair.Value.Seen).Select(pair => Find(pair.Key.ProcessId, pair.Value)).OfType<MemoryGrower>()
            .OrderByDescending(grower => grower.GrowthBytes).ThenBy(grower => grower.ProcessId)
    ];

    /// <summary>Record one live, uncompacted sample; reads at most once a minute.</summary>
    /// <returns>Whether a new hour started, which is when saving is worthwhile.</returns>
    public bool Observe(MonitorSample full)
    {
        ArgumentNullException.ThrowIfNull(full);
        if (!UsageLedger.IsValid(full) ||
            _observed is { } last && (full.Timestamp - last).Duration() < ObservationInterval) return false;
        var hour = HourOf(full.Timestamp);
        var newHour = _observed is not { } previous || HourOf(previous) != hour;
        _observed = full.Timestamp;
        foreach (var tracked in _processes.Values) tracked.Absences++;
        foreach (var process in full.Processes)
        {
            if (!_processes.TryGetValue(process.Identity, out var tracked))
            {
                if (_processes.Count >= MaxProcesses) continue;
                _processes.Add(process.Identity, tracked = new Tracked());
            }

            if (!tracked.Seen) _growers = null;
            tracked.Seen = true;
            tracked.Absences = 0;
            tracked.Name = process.Name;
            if (process.AppName.Length > 0) tracked.AppName = process.AppName;
            if (process.PrivateBytes is { } bytes) tracked.Record(hour, (long)Math.Min(bytes, long.MaxValue));
        }

        var count = _processes.Count;
        foreach (var (id, tracked) in _processes)
            if (tracked.Absences >= RetireAfterAbsences)
                _processes.Remove(id);
        if (newHour || _processes.Count != count) _growers = null;
        return newHour;
    }

    private static int HourOf(DateTimeOffset time) => (int)(time.ToUnixTimeSeconds() / 3600);

    private static MemoryGrower? Find(int processId, Tracked tracked)
    {
        // The first hour holds startup, and the last one is still in progress.
        var hours = tracked.Hours.Count < MinimumHours + 2
            ? []
            : tracked.Hours.GetRange(1, tracked.Hours.Count - 2).ToArray();
        if (hours.Length == 0) return null;
        // A process that was steady for days and then started growing shows only in the recent hours.
        return Find(hours) ?? (hours.Length > RecentHours ? Find(hours.AsSpan(^RecentHours..)) : null);

        MemoryGrower? Find(ReadOnlySpan<HourlyLow> period)
        {
            var third = period.Length / 3;
            var from = Median(period[..third]);
            var middle = Median(period[third..^third]);
            var to = Median(period[^third..]);
            var growth = to - from;
            // Both halves must contribute, so one jump such as opening a large file is not steady growth.
            if (growth < MinimumGrowthBytes || growth < from * MinimumGrowthRatio ||
                Math.Min(middle - from, to - middle) < growth / 4 ||
                Lowest(period[^third..]) <= Highest(period[..third]) ||
                // Memory that was given back along the way is a cycle, not steady growth.
                Lowest(period[third..^third]) < from) return null;
            return new MemoryGrower(processId, tracked.Name, tracked.AppName, from, to,
                period[^(third - third / 2)].Hour - period[third / 2].Hour);
        }
    }

    private static long Median(ReadOnlySpan<HourlyLow> hours)
    {
        var sorted = new long[hours.Length];
        for (var i = 0; i < sorted.Length; i++) sorted[i] = hours[i].Bytes;
        Array.Sort(sorted);
        return sorted[sorted.Length / 2];
    }

    private static long Lowest(ReadOnlySpan<HourlyLow> hours)
    {
        var lowest = long.MaxValue;
        foreach (var hour in hours) lowest = Math.Min(lowest, hour.Bytes);
        return lowest;
    }

    private static long Highest(ReadOnlySpan<HourlyLow> hours)
    {
        var highest = 0L;
        foreach (var hour in hours) highest = Math.Max(highest, hour.Bytes);
        return highest;
    }

    public State Export() => new(1,
    [
        .. _processes.Where(pair => pair.Value.Hours.Count > 0).Select(pair => new SavedProcess(pair.Key.ProcessId,
            pair.Key.StartToken, pair.Key.Domain, pair.Value.Name, pair.Value.AppName, [.. pair.Value.Hours]))
    ]);

    public static MemoryGrowth Restore(State state)
    {
        if (state is not { Version: 1, Processes.Length: <= MaxProcesses })
            throw new InvalidDataException("Invalid memory growth history.");
        var result = new MemoryGrowth();
        foreach (var process in state.Processes)
        {
            if (!Valid(process) || !result._processes.TryAdd(
                    new ProcessLifetimeIdentity(process.ProcessId, process.StartToken, process.Domain),
                    new Tracked(process.Hours) { Name = process.Name, AppName = process.AppName }))
                throw new InvalidDataException("Invalid memory growth process.");
        }

        return result;
    }

    private static bool Valid(SavedProcess? process)
    {
        if (process is not { ProcessId: >= 0, StartToken: >= 0, Name.Length: <= 4096, AppName.Length: <= 4096,
                Hours.Length: <= RetainedHours } || !Enum.IsDefined(process.Domain)) return false;
        for (var i = 0; i < process.Hours.Length; i++)
            if (process.Hours[i] is not { Hour: >= 0, Bytes: >= 0 } ||
                i > 0 && process.Hours[i].Hour <= process.Hours[i - 1].Hour)
                return false;
        return true;
    }

    public static async Task<MemoryGrowth> LoadAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path)) return new MemoryGrowth();
        var options = new JsonSerializerOptions();
        options.Converters.Add(new BoundedArrayJsonConverter<SavedProcess>(MaxProcesses));
        options.Converters.Add(new BoundedArrayJsonConverter<HourlyLow>(RetainedHours));
        return Restore(await GzipJson.LoadAsync<State>(path, "memory growth history", FileBytes, DecodedBytes, token,
            options).ConfigureAwait(false));
    }

    public static Task SaveAsync(string path, State state) =>
        GzipJson.SaveAsync(path, state, "memory growth history", FileBytes, DecodedBytes);

    private sealed class Tracked(IEnumerable<HourlyLow>? hours = null)
    {
        public string Name { get; set; } = "";
        public string AppName { get; set; } = "";
        public int Absences { get; set; }
        /// <summary>Whether this session has observed the process.</summary>
        public bool Seen { get; set; }
        public List<HourlyLow> Hours { get; } = [.. hours ?? []];

        public void Record(int hour, long bytes)
        {
            // A clock set back would otherwise leave hours that have not happened yet.
            while (Hours.Count > 0 && Hours[^1].Hour > hour) Hours.RemoveAt(Hours.Count - 1);
            if (Hours.Count > 0 && Hours[^1].Hour == hour)
            {
                if (bytes < Hours[^1].Bytes) Hours[^1] = new HourlyLow(hour, bytes);
                return;
            }

            if (Hours.Count == RetainedHours) Hours.RemoveAt(0);
            Hours.Add(new HourlyLow(hour, bytes));
        }
    }
}
