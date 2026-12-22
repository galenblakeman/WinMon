using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>What an alert watches; stored by name in preferences.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AlertCondition>))]
public enum AlertCondition
{
    PrimaryDiskSpace,
    SecondaryDiskSpace,
    ApplicationExited,
    ServiceStopped
}

/// <summary>One alert as the user set it. Alerts notify and never save a capture.</summary>
/// <param name="Seconds">Consecutive samples in which the condition must hold.</param>
public sealed record AlertSetting(AlertCondition Condition, bool Enabled, int Seconds)
{
    public const int MaxTargetsPerCondition = 8;
    public const double MaximumFreeGiB = 1_048_576;
    public const double DefaultFreeGiB = 10;

    /// <summary>The executable name, executable path or service name; empty for a drive.</summary>
    public string Target { get; init; } = "";

    /// <summary>Free space below which a drive alert holds; unused by the other conditions.</summary>
    public double FreeGiB { get; init; } = DefaultFreeGiB;

    [JsonIgnore]
    public bool IsDiskSpace => Condition is AlertCondition.PrimaryDiskSpace or AlertCondition.SecondaryDiskSpace;

    /// <summary>One alert for each drive; app and service alerts are added by the user.</summary>
    public static AlertSetting[] Defaults =>
    [
        new(AlertCondition.PrimaryDiskSpace, false, 30), new(AlertCondition.SecondaryDiskSpace, false, 30)
    ];

    /// <summary>A copy inside the ranges the settings accept.</summary>
    public AlertSetting Normalized()
    {
        // Deserialized settings can contain null despite the non-nullable declaration.
        // ReSharper disable once NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
        var target = IsDiskSpace ? "" : (Target ?? "").Trim();
        return this with
        {
            Seconds = Math.Clamp(Seconds, 1, 300),
            Target = target.Length > 512 ? target[..512] : target,
            FreeGiB = double.IsFinite(FreeGiB) ? Math.Clamp(FreeGiB, 1, MaximumFreeGiB) : DefaultFreeGiB
        };
    }

    /// <summary>One alert per drive, then distinct app and service alerts up to the limit.</summary>
    public static AlertSetting[] NormalizeAlerts(IEnumerable<AlertSetting?>? alerts)
    {
        var stored = (alerts ?? []).OfType<AlertSetting>().Select(alert => alert.Normalized()).ToArray();
        return
        [
            .. Defaults.Select(fallback =>
                stored.FirstOrDefault(alert => alert.Condition == fallback.Condition) ?? fallback),
            .. Targets(AlertCondition.ApplicationExited), .. Targets(AlertCondition.ServiceStopped)
        ];

        IEnumerable<AlertSetting> Targets(AlertCondition condition) => stored
            .Where(alert => alert.Condition == condition && alert.Target.Length > 0)
            .DistinctBy(alert => alert.Target, StringComparer.OrdinalIgnoreCase).Take(MaxTargetsPerCondition);
    }
}

/// <summary>An alert whose condition held for its duration.</summary>
/// <param name="FreeBytes">The drive's free space in <paramref name="Sample"/>; null for the other conditions.</param>
public sealed record AlertFired(AlertSetting Alert, MonitorSample Sample, ulong? FreeBytes = null);

/// <summary>
/// Decides when alerts fire, from live samples in order. No WPF and no I/O. See docs/design/ALERT-ONLY-RULES.md.
/// </summary>
/// <remarks>
/// Unknown readings and gaps break the run and are never evidence of an exit, a stop or low space. An app or service
/// must have been seen running before its alert can fire, and again before it can repeat.
/// </remarks>
public sealed class AlertRules(IEnumerable<AlertSetting> alerts, TimeSpan cooldown,
    ProcessIdentityPolicy? identityPolicy = null)
{
    private const double BytesPerGiB = 1L << 30;
    private readonly ProcessIdentityPolicy _identityPolicy = identityPolicy ?? ProcessIdentityPolicy.Windows;
    private readonly State[] _alerts =
        [.. alerts.Where(alert => alert.Enabled).Select(alert => new State(alert.Normalized()))];

    /// <summary>Feed one live, uncompacted sample; returns the alerts it completed.</summary>
    public IReadOnlyList<AlertFired> Observe(MonitorSample full, ServiceFrame? services = null)
    {
        ArgumentNullException.ThrowIfNull(full);
        if (_alerts.Length == 0) return [];
        List<AlertFired>? fired = null;
        var moment = ProcessRanking.Moment(full);
        foreach (var state in _alerts)
        {
            // The same tolerance as capture rules: a late sample cannot vouch for the seconds it skipped.
            if (full.IsGap || (state.Seen is { } previous && (moment <= previous || moment - previous > 2.5)))
                state.Break();
            state.Seen = moment;
            if (full.IsGap) continue;
            if (Advance(state, full, services, moment))
                (fired ??= []).Add(new AlertFired(state.Alert, full,
                    state.Alert.IsDiskSpace ? Drive(state.Alert, full.Resources).Free : null));
        }

        return fired ?? (IReadOnlyList<AlertFired>)[];
    }

    private bool Advance(State state, MonitorSample full, ServiceFrame? services, double moment)
    {
        var alert = state.Alert;
        var (holds, clear) = alert.Condition switch
        {
            AlertCondition.ApplicationExited => Opposite(IsRunning(alert.Target, full)),
            AlertCondition.ServiceStopped => Opposite(IsServiceRunning(alert.Target, full, services)),
            _ => LowSpace(state, full.Resources)
        };
        state.Clear = clear ? state.Clear + 1 : 0;
        // Seeing an app or service once proves that it runs; free space can hover, so it must stay clear.
        if (clear && state.Clear >= (alert.IsDiskSpace ? alert.Seconds : 1)) state.Armed = true;
        state.Holding = holds && state.Armed ? state.Holding + 1 : 0;
        if (state.Holding < alert.Seconds ||
            (state.LastFired is { } last && moment - last < cooldown.TotalSeconds)) return false;
        state.LastFired = moment;
        state.Armed = false;
        state.Break();
        return true;
    }

    private static (bool Holds, bool Clear) Opposite(bool? running)
    {
        return (running == false, running == true);
    }

    private static (bool Holds, bool Clear) LowSpace(State state, ResourceSample resources)
    {
        var (name, free) = Drive(state.Alert, resources);
        if (name.Length > 0 && !string.Equals(name, state.Drive, StringComparison.OrdinalIgnoreCase))
        {
            // Another drive was chosen; its first low reading is news.
            state.Break();
            state.Drive = name;
            state.Armed = true;
            state.LastFired = null;
        }

        if (name.Length == 0 || free is not { } bytes) return (false, false);
        var limit = state.Alert.FreeGiB * BytesPerGiB;
        return (bytes < limit, bytes > limit * 1.1);
    }

    private static (string Name, ulong? Free) Drive(AlertSetting alert, ResourceSample resources)
    {
        return alert.Condition == AlertCondition.SecondaryDiskSpace
            ? (resources.SecondaryDiskName, resources.SecondaryDiskFreeBytes)
            : (resources.DiskName, resources.DiskFreeBytes);
    }

    /// <summary>Whether any process matches the target; null when this sample cannot prove it either way.</summary>
    private bool? IsRunning(string target, MonitorSample full)
    {
        if (full.ResourceOnly || full.CompactedProcesses > 0 || full.Processes.Count == 0 ||
            (full.TotalCpuPercent is null && !full.IndependentProcessReadings)) return null;
        var application = new ApplicationTarget(target, _identityPolicy);
        var unknown = false;
        for (var i = 0; i < full.Processes.Count; i++)
        {
            var process = full.Processes[i];
            if (application.Matches(process)) return true;
            unknown |= application.CouldMatch(process);
        }

        return unknown ? null : false;
    }

    private static bool? IsServiceRunning(string target, MonitorSample full, ServiceFrame? services)
    {
        const uint stopped = 1, running = 4;
        if (services is not { Available: true } || !SampleKey.Of(full).Matches(services.Sample)) return null;
        // Indexed, because enumerating hundreds of small lists allocates an enumerator for each.
        for (var i = 0; i < services.Groups.Count; i++)
        {
            var hosted = services.Groups[i].Services;
            for (var j = 0; j < hosted.Count; j++)
                if (string.Equals(hosted[j].Name, target, StringComparison.OrdinalIgnoreCase))
                    // Paused and changing states prove neither.
                    return hosted[j].State switch { running => true, stopped => false, _ => null };
        }

        return null;
    }

    private sealed class State(AlertSetting alert)
    {
        public AlertSetting Alert { get; } = alert;
        public bool Armed { get; set; } = alert.IsDiskSpace;
        public int Holding { get; set; }
        public int Clear { get; set; }
        public double? Seen { get; set; }
        public double? LastFired { get; set; }
        public string Drive { get; set; } = "";

        public void Break()
        {
            Holding = 0;
            Clear = 0;
        }
    }
}

/// <summary>An executable name or absolute path typed by the user, matched the same way for captures and alerts.</summary>
internal readonly struct ApplicationTarget
{
    private readonly string _target;
    private readonly ProcessIdentityPolicy _policy;
    private readonly bool _windows, _qualified;

    internal ApplicationTarget(string target, ProcessIdentityPolicy policy)
    {
        _target = target;
        _policy = policy;
        _windows = policy.Id == ProcessIdentityPolicy.Windows.Id;
        _qualified = Path.IsPathFullyQualified(target) ||
                     (_windows ? target.Contains('\\') || target.Contains(':') : target.StartsWith('/'));
    }

    internal bool Matches(ProcessUsage process)
    {
        if (_qualified) return _policy.Comparer.Equals(process.ImagePath, _target);
        return _windows ? MatchesWindowsName(process, _target) : MatchesPortableName(process, _target);
    }

    /// <summary>Whether a process with an unreadable path has the name that a path target needs.</summary>
    internal bool CouldMatch(ProcessUsage process)
    {
        if (!_qualified || process.ImagePath.Length > 0) return false;
        var name = _target[(_target.LastIndexOfAny(['\\', '/']) + 1)..];
        return _windows ? MatchesWindowsName(process, name) : MatchesPortableName(process, name);
    }

    private static bool MatchesWindowsName(ProcessUsage process, string target)
    {
        // Names have no extension, so "editor.exe" can only match one when the path is unreadable.
        if (process.ImagePath.Length == 0 && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            process.Name.AsSpan().Equals(target.AsSpan(0, target.Length - 4), StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(process.Name, target, StringComparison.OrdinalIgnoreCase)) return true;
        // Compare lengths and the extension's position first: this runs for every process each second.
        var file = WindowsFileName(process.ImagePath);
        if (file.Length < target.Length) return false;
        return (file.Length == target.Length || file.LastIndexOf('.') == target.Length) &&
               file[..target.Length].Equals(target, StringComparison.OrdinalIgnoreCase);
    }

    // Windows identities must interpret backslashes even on Unix test/archive hosts.
    private static ReadOnlySpan<char> WindowsFileName(string path)
    {
        return OperatingSystem.IsWindows()
            ? Path.GetFileName(path.AsSpan())
            : Path.GetFileName(path.AsSpan()[(path.LastIndexOf('\\') + 1)..]);
    }

    private bool MatchesPortableName(ProcessUsage process, string target)
    {
        var path = process.ImagePath;
        var name = path[(path.LastIndexOf('/') + 1)..];
        return _policy.Comparer.Equals(process.Name, target) || _policy.Comparer.Equals(name, target);
    }
}
