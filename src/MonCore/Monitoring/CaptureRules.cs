using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>What an automatic capture rule watches; stored by name in preferences.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaptureMetric>))]
public enum CaptureMetric
{
    Cpu,
    Memory,
    PrimaryDisk,
    SecondaryDisk,
    Network,
    Gpu,
    Process,
    ApplicationCpu,
    ApplicationMemory,
    ApplicationNetwork,
    ServiceCpu,
    ServiceMemory,
    ServiceNetwork,
    CpuTemperature,
    GpuTemperature,
    PrimaryDiskTemperature,
    SecondaryDiskTemperature,
    CpuPerformanceLimited,
    GpuThermalLimited,
    PrimaryDiskLatency,
    SecondaryDiskLatency,
    CommitUtilizationPercent,
    PagingReadsPerSecond,
    NetworkProbeLatency,
    NetworkProbeTimeout,
    AppNotResponding
}

/// <summary>One automatic capture rule as the user set it.</summary>
/// <param name="Threshold">
/// Percent for machine resources and disk active time, milliseconds for disk latency, Mbps for network, and percent of one logical processor for
/// <see cref="CaptureMetric.Process"/>.
/// </param>
/// <param name="Seconds">Consecutive qualifying samples, or completed probes for a probe rule.</param>
public sealed record CaptureRuleSetting(CaptureMetric Metric, bool Enabled, double Threshold, int Seconds)
{
    public const int MaxTargetsPerMetric = 8;

    /// <summary>The frozen app rule, stored apart from <see cref="Defaults"/> because older versions reject metric names they do not know.</summary>
    public static CaptureRuleSetting NotResponding => new(CaptureMetric.AppNotResponding, false, 1, 3);

    public string Target { get; init; } = "";

    /// <summary>Gets a value indicating whether the rule only notifies, saving no report, incident or marker.</summary>
    public bool AlertOnly { get; init; }

    [JsonIgnore]
    public bool IsTargeted => Metric is CaptureMetric.ApplicationCpu or CaptureMetric.ApplicationMemory
        or CaptureMetric.ApplicationNetwork or
        CaptureMetric.ServiceCpu or CaptureMetric.ServiceMemory or CaptureMetric.ServiceNetwork || IsProbe;

    [JsonIgnore]
    public bool IsProbe => CaptureRules.IsProbeMetric(Metric);

    [JsonIgnore]
    public bool IsService =>
        Metric is CaptureMetric.ServiceCpu or CaptureMetric.ServiceMemory or CaptureMetric.ServiceNetwork;

    [JsonIgnore] public bool IsMemory => Metric is CaptureMetric.ApplicationMemory or CaptureMetric.ServiceMemory;

    [JsonIgnore]
    public bool IsNetwork =>
        Metric is CaptureMetric.Network or CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork;

    [JsonIgnore]
    public bool IsProcessCpu =>
        Metric is CaptureMetric.Process or CaptureMetric.ApplicationCpu or CaptureMetric.ServiceCpu;

    /// <summary>One rule per metric, in display order; CPU is the one enabled when the feature is turned on.</summary>
    public static CaptureRuleSetting[] Defaults =>
    [
        new(CaptureMetric.Cpu, true, 90, 10), new(CaptureMetric.Memory, false, 90, 30),
        new(CaptureMetric.PrimaryDisk, false, 95, 15), new(CaptureMetric.SecondaryDisk, false, 95, 15),
        new(CaptureMetric.Network, false, 50, 10), new(CaptureMetric.Gpu, false, 95, 10),
        new(CaptureMetric.Process, false, 90, 30),
        new(CaptureMetric.ApplicationCpu, false, 90, 30), new(CaptureMetric.ApplicationMemory, false, 1024, 30),
        new(CaptureMetric.ApplicationNetwork, false, 50, 10), new(CaptureMetric.ServiceCpu, false, 90, 30),
        new(CaptureMetric.ServiceMemory, false, 1024, 30), new(CaptureMetric.ServiceNetwork, false, 50, 10),
        new(CaptureMetric.CpuTemperature, false, 85, 30), new(CaptureMetric.GpuTemperature, false, 85, 30),
        new(CaptureMetric.PrimaryDiskTemperature, false, 60, 30),
        new(CaptureMetric.SecondaryDiskTemperature, false, 60, 30),
        new(CaptureMetric.CpuPerformanceLimited, false, 1, 10), new(CaptureMetric.GpuThermalLimited, false, 1, 10),
        new(CaptureMetric.PrimaryDiskLatency, false, 25, 10), new(CaptureMetric.SecondaryDiskLatency, false, 25, 10),
        new(CaptureMetric.CommitUtilizationPercent, false, 90, 30),
        new(CaptureMetric.PagingReadsPerSecond, false, 100, 30),
        new(CaptureMetric.NetworkProbeLatency, false, 100, 3), new(CaptureMetric.NetworkProbeTimeout, false, 1, 3)
    ];

    /// <summary>The highest threshold a rule accepts; percent rules stop at 100.</summary>
    public static double MaximumThreshold(CaptureMetric metric)
    {
        if (ThermalMetrics.IsThermal(metric)) return ThermalMetrics.IsTemperature(metric) ? 150 : 1;
        if (CaptureRules.IsDiskLatency(metric)) return 60_000;
        return MaximumNonThermalThreshold(metric);
    }

    private static double MaximumNonThermalThreshold(CaptureMetric metric)
    {
        return metric switch
        {
            CaptureMetric.PagingReadsPerSecond => 1_000_000,
            CaptureMetric.NetworkProbeLatency => 999,
            CaptureMetric.NetworkProbeTimeout or CaptureMetric.AppNotResponding => 1,
            CaptureMetric.Network or CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork => 100_000,
            CaptureMetric.Process or CaptureMetric.ApplicationCpu or CaptureMetric.ServiceCpu => 25_600,
            CaptureMetric.ApplicationMemory or CaptureMetric.ServiceMemory => 1_048_576,
            _ => 100
        };
    }

    /// <summary>A copy inside the ranges the settings accept.</summary>
    public CaptureRuleSetting Normalized()
    {
        var threshold = double.IsFinite(Threshold) ? Threshold :
            Metric == CaptureMetric.AppNotResponding ? 1 : Defaults.First(d => d.Metric == Metric).Threshold;
        var target = (Target ?? "").Trim();
        return this with
        {
            Threshold = Math.Clamp(threshold, IsNetwork ? 0.1 : 1, MaximumThreshold(Metric)),
            Seconds = Math.Clamp(Seconds, 1, 300),
            Target = target.Length > 512 ? target[..512] : target
        };
    }

    /// <summary>The stored frozen app rule with only its switches and duration kept; null reads as the default.</summary>
    public static CaptureRuleSetting NormalizeNotResponding(CaptureRuleSetting? stored)
    {
        return stored is null
            ? NotResponding
            : (stored with { Metric = CaptureMetric.AppNotResponding, Threshold = 1, Target = "" }).Normalized();
    }

    /// <summary>Normalize stored rules without reading the desktop's other preferences.</summary>
    public static CaptureRuleSetting[] NormalizeRules(IEnumerable<CaptureRuleSetting> rules)
    {
        var stored = rules.ToArray();
        return Defaults.SelectMany(fallback =>
        {
            var matching = stored.Where(rule => rule?.Metric == fallback.Metric).Select(rule => rule.Normalized());
            if (!fallback.IsTargeted) return new[] { matching.FirstOrDefault() ?? fallback };
            var targets = matching.Where(rule => rule.Target.Length > 0 &&
                    (!rule.IsProbe || NetworkProbeReading.IsValidTarget(rule.Target)))
                .DistinctBy(rule => rule.Target, StringComparer.OrdinalIgnoreCase).Take(MaxTargetsPerMetric).ToArray();
            return targets.Length > 0 ? targets :
                [(fallback.IsProbe ? fallback : matching.FirstOrDefault() ?? fallback) with { Enabled = false }];
        }).ToArray();
    }
}

/// <summary>A rule that held for its duration.</summary>
/// <param name="Fired">The live, uncompacted sample that completed the duration.</param>
/// <param name="Peak">The run's highest sample, uncompacted.</param>
/// <param name="Run">The rule's value in each sample of the run, oldest first.</param>
/// <param name="Process">The process that triggered a <see cref="CaptureMetric.Process"/> or frozen app rule.</param>
public sealed record CaptureFired(
    CaptureRuleSetting Rule,
    MonitorSample Fired,
    MonitorSample Peak,
    double PeakValue,
    IReadOnlyList<double> Run,
    ProcessUsage? Process = null);

/// <summary>
/// Decides when automatic capture rules fire, from live samples in order. No WPF and no file I/O.
/// </summary>
/// <remarks>
/// A rule fires after its value stays above the threshold for its number of consecutive valid samples. A gap or a
/// missing reading breaks the run without counting as below. After firing, a rule re-arms only once the value has
/// stayed below the threshold minus a margin for its duration (hysteresis), and fires again only after the cooldown,
/// so a value hovering at the threshold does not fire repeatedly. See docs/design/AUTO-CAPTURE.md.
/// </remarks>
/// <param name="paused">Whether the user suspended a process, which is then stopped on purpose rather than frozen.</param>
public sealed class CaptureRules(IReadOnlyList<CaptureRuleSetting> rules, TimeSpan cooldown, int logicalProcessors,
    ProcessIdentityPolicy? identityPolicy = null,
    Func<CaptureRuleSetting, MonitorSample, ProcessNetworkFrame?, double?>? scopedValue = null,
    Func<ProcessUsage, bool>? paused = null)
{
    private readonly ProcessIdentityPolicy _identityPolicy = identityPolicy ?? ProcessIdentityPolicy.Windows;
    private readonly RuleState[] _rules =
        [.. rules.Where(rule => rule.Enabled).Select(rule => new RuleState(rule.Normalized()))];

    private readonly List<ProcessLifetimeIdentity> _absent = [];

    /// <summary>Feed one live, uncompacted sample; returns the rules it completed.</summary>
    public IReadOnlyList<CaptureFired> Observe(MonitorSample full, ServiceFrame? services = null,
        ProcessNetworkFrame? network = null)
    {
        ArgumentNullException.ThrowIfNull(full);
        List<CaptureFired>? fired = null;
        var moment = ProcessRanking.Moment(full);
        foreach (var state in _rules)
        {
            var rule = state.Setting;
            if (rule.Metric == CaptureMetric.Process)
            {
                ObserveProcesses(state, full, CanObserveProcesses(full), moment, ref fired);
                continue;
            }

            if (rule.Metric == CaptureMetric.AppNotResponding)
            {
                ObserveFrozenApps(state, full, CanObserveProcesses(full), moment, ref fired);
                continue;
            }

            if (rule.IsProbe)
            {
                if (ObserveProbe(state, full, moment) is { } probeResult) (fired ??= []).Add(probeResult);
                continue;
            }

            UpdateResourceIdentity(state, full);
            var value = rule.IsTargeted ? ScopedValue(rule, full, services, network) : Value(rule.Metric, full);
            if (Step(state, state.Run, full.IsGap ? null : value, full, moment) is { } result)
                (fired ??= []).Add(result);
        }

        return fired ?? (IReadOnlyList<CaptureFired>)[];
    }

    private CaptureFired? ObserveProbe(RuleState state, MonitorSample sample, double moment)
    {
        var run = state.Run;
        if (sample.IsGap || (state.LastFrame is { } previous && (moment <= previous || moment - previous > 2.5)))
        {
            run.Break();
            run.Below = 0;
            run.Seen = null;
        }

        state.LastFrame = moment;
        if (sample.IsGap || sample.Resources.NetworkProbe is not { } probe ||
            !string.Equals(probe.Target, state.Setting.Target, StringComparison.OrdinalIgnoreCase))
            return null;

        var value = state.Setting.Metric switch
        {
            CaptureMetric.NetworkProbeLatency when probe.Outcome == NetworkProbeOutcome.Reply =>
                probe.RoundTripMilliseconds,
            CaptureMetric.NetworkProbeTimeout when probe.Outcome == NetworkProbeOutcome.Timeout => 1d,
            CaptureMetric.NetworkProbeTimeout when probe.Outcome == NetworkProbeOutcome.Reply => 0d,
            _ => (double?)null
        };
        // The sampler rotates through up to three targets at five-second intervals. Allow
        // for sample scheduling and reply delivery, while expiring evidence from stalled probes.
        return Step(state, run, value, sample, moment, maximumGap: 20);
    }

    private static bool CanObserveProcesses(MonitorSample sample)
    {
        return !sample.IsGap && (sample.TotalCpuPercent is not null || sample.IndependentProcessReadings);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateResourceIdentity(RuleState state, MonitorSample sample)
    {
        var metric = state.Setting.Metric;
        var latency = IsDiskLatency(metric);
        if (!latency && !ThermalMetrics.IsThermal(metric)) return;
        var identity = metric switch
        {
            CaptureMetric.PrimaryDiskLatency => sample.Resources.DiskName,
            CaptureMetric.SecondaryDiskLatency => sample.Resources.SecondaryDiskName,
            _ => ThermalMetrics.Identity(metric, sample.Resources)
        };
        var run = state.Run;
        var hasIdentity = !latency || identity.Length > 0;
        var changed = run.Identity != identity && hasIdentity;
        if (changed)
        {
            run.Break();
            run.Below = 0;
        }

        if (changed && latency)
        {
            run.Armed = true;
            state.LastFired = null;
        }

        if (hasIdentity) run.Identity = identity;
    }

    private double? ScopedValue(CaptureRuleSetting rule, MonitorSample full, ServiceFrame? services,
        ProcessNetworkFrame? network)
    {
        // Adapters can evaluate scoped resources using native memory and job semantics.
        if (scopedValue is not null) return scopedValue(rule, full, network);
        var processes = ScopedProcesses(rule, full, services);
        if (processes.Count == 0) return null;
        if (rule.IsMemory) return ScopedMemory(processes);
        if (!rule.IsNetwork) return ScopedCpu(processes);
        return NetworkValue(processes, network);
    }

    private static double? ScopedMemory(IReadOnlyList<ProcessUsage> processes)
    {
        return processes.All(p => p.PrivateBytes is not null)
            ? processes.Sum(p => (double)p.PrivateBytes!.Value) / (1024 * 1024)
            : null;
    }

    private double? ScopedCpu(IReadOnlyList<ProcessUsage> processes)
    {
        return processes.All(p => p.ObservedCpuPercent is not null)
            ? processes.Sum(p => p.CpuPercent) * logicalProcessors
            : null;
    }

    private IReadOnlyList<ProcessUsage> ScopedProcesses(CaptureRuleSetting rule, MonitorSample full,
        ServiceFrame? services)
    {
        if (rule.Target.Length == 0) return [];
        if (rule.IsService)
        {
            if (services is not { Available: true } || !SampleKey.Of(full).Matches(services.Sample)) return [];
            var group = services.Groups.FirstOrDefault(g =>
                g.Services.Any(s => string.Equals(s.Name, rule.Target, StringComparison.OrdinalIgnoreCase)));
            // Shared host counters cannot be assigned to one named service.
            if (group is null || group.Shared) return [];
            return group.Processes;
        }

        var application = new ApplicationTarget(rule.Target, _identityPolicy);
        return full.Processes.Where(p => application.Matches(p)).ToArray();
    }

    private static double? NetworkValue(IReadOnlyList<ProcessUsage> processes, ProcessNetworkFrame? network)
    {
        if (network is null ||
            (network.Quality & ~(ProcessNetworkQuality.Provisional | ProcessNetworkQuality.Incomplete)) !=
            0) return null;
        double receive = 0, send = 0;
        foreach (var process in processes)
        {
            var reading = network.Processes.FirstOrDefault(p =>
                p.Identity == process.Identity && (p.ImagePath is null || p.ImagePath == process.ImagePath));
            if (reading?.ReceiveBytesPerSecond is not { } rx || reading.SendBytesPerSecond is not { } tx) return null;
            receive += rx;
            send += tx;
        }

        return Math.Max(receive, send) * 8 / 1_000_000;
    }

    private void ObserveProcesses(RuleState state, MonitorSample full, bool valid, double moment,
        ref List<CaptureFired>? fired)
    {
        if (!valid)
        {
            // A gap lists no processes; it breaks every run but is not evidence that any process exited.
            foreach (var run in state.ProcessRuns.Values) Step(state, run, null, full, moment);
            return;
        }

        foreach (var process in full.Processes)
        {
            var key = process.Identity;
            if (!state.ProcessRuns.TryGetValue(key, out var run)) state.ProcessRuns[key] = run = new Run();
            if (Step(state, run, process.ObservedCpuPercent * logicalProcessors, full, moment) is { } result)
                (fired ??= []).Add(result with { Process = process });
        }

        ForgetAbsentProcesses(state.ProcessRuns, moment);
    }

    /// <summary>Follow only apps that are or recently were frozen, so a healthy sample costs one pass over the list.</summary>
    private void ObserveFrozenApps(RuleState state, MonitorSample full, bool valid, double moment,
        ref List<CaptureFired>? fired)
    {
        var runs = state.ProcessRuns;
        if (!valid)
        {
            foreach (var run in runs.Values) Step(state, run, null, full, moment);
            return;
        }

        foreach (var process in full.Processes)
        {
            if (!process.NotResponding && runs.Count == 0) continue;
            var key = process.Identity;
            if (!runs.TryGetValue(key, out var run))
            {
                if (!process.NotResponding) continue;
                runs[key] = run = new Run();
            }

            // An unreadable window list is unknown, not a recovery.
            double? value = process.HasAppWindow is null || (process.NotResponding && paused?.Invoke(process) == true)
                ? null
                : process.NotResponding ? 1 : 0;
            if (Step(state, run, value, full, moment) is { } result)
                (fired ??= []).Add(result with { Process = process });
            // A responding app whose run is armed again is no different from one never seen frozen.
            if (value is 0 && run.Armed) _absent.Add(key);
        }

        ForgetAbsentProcesses(runs, moment);
    }

    private void ForgetAbsentProcesses(Dictionary<ProcessLifetimeIdentity, Run> runs, double moment)
    {
        // A lifetime missing from a valid sample has exited or become unreadable; a reused PID starts afresh.
        foreach (var (key, run) in runs)
            // Seen is assigned from this exact sample's moment, so equality distinguishes current from stale runs.
            // ReSharper disable once CompareOfFloatsByEqualityOperator
            if (run.Seen != moment)
                _absent.Add(key);
        foreach (var key in _absent) runs.Remove(key);
        _absent.Clear();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private CaptureFired? Step(RuleState state, Run run, double? value, MonitorSample sample, double moment,
        double maximumGap = 2.5)
    {
        if (run.Seen is { } previous && (moment <= previous || moment - previous > maximumGap))
        {
            run.Break();
            run.Below = 0;
        }

        run.Seen = moment;
        var rule = state.Setting;
        if (value is not { } current)
        {
            run.Break();
            run.Below = 0;
            return null;
        }

        var inclusive = ThermalMetrics.IsThermal(rule.Metric) ||
                        rule.Metric is CaptureMetric.NetworkProbeTimeout or CaptureMetric.AppNotResponding;
        if (inclusive ? current >= rule.Threshold : current > rule.Threshold)
            return AdvanceAbove(state, run, current, sample, moment);

        run.Break();
        RearmBelow(rule, run, current);
        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private CaptureFired? AdvanceAbove(RuleState state, Run run, double current, MonitorSample sample, double moment)
    {
        var rule = state.Setting;
        run.Below = 0;
        if (!run.Armed) return null;
        var peak = AppendReading(run, current, sample);
        if (run.Values.Count < rule.Seconds ||
            (state.LastFired is { } last && moment - last < cooldown.TotalSeconds))
            return null;
        var result = new CaptureFired(rule, sample, peak, run.PeakValue, [.. run.Values]);
        state.LastFired = moment;
        run.Armed = false;
        run.Break();
        return result;
    }

    private static MonitorSample AppendReading(Run run, double current, MonitorSample sample)
    {
        run.Values.Add(current);
        // A run held back by the cooldown can last hours; the report needs only its recent values.
        if (run.Values.Count > 300) run.Values.RemoveAt(0);
        if (run.Peak is null || current > run.PeakValue)
        {
            run.Peak = sample;
            run.PeakValue = current;
        }

        return run.Peak;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RearmBelow(CaptureRuleSetting rule, Run run, double current)
    {
        run.Below = current < rule.Threshold - Margin(rule) ? run.Below + 1 : 0;
        if (!run.Armed && run.Below >= rule.Seconds) run.Armed = true;
    }

    /// <summary>How far below the threshold a value must fall to count toward re-arming.</summary>
    /// <remarks>Never more than half the threshold, so a low threshold, which Settings allows from 1, can still re-arm.</remarks>
    private static double Margin(CaptureRuleSetting rule)
    {
        return rule.Metric == CaptureMetric.Network ? rule.Threshold / 10 : Math.Min(5, rule.Threshold / 2);
    }

    /// <summary>The value a machine rule compares; null when the reading is unavailable.</summary>
    public static double? Value(CaptureMetric metric, MonitorSample sample)
    {
        var r = sample.Resources;
        if (ThermalMetrics.IsThermal(metric)) return sample.IsGap ? null : ThermalMetrics.Value(metric, r);
        if (IsDiskLatency(metric)) return sample.IsGap ? null : LatencyValue(metric, r);
        if (sample.IsGap && metric is CaptureMetric.CommitUtilizationPercent or CaptureMetric.PagingReadsPerSecond)
            return null;
        return MachineValue(metric, sample, r);
    }

    private static double? MachineValue(CaptureMetric metric, MonitorSample sample, ResourceSample r)
    {
        return metric switch
        {
            CaptureMetric.Cpu => sample.TotalCpuPercent,
            CaptureMetric.Memory => r.MemoryPercent,
            CaptureMetric.CommitUtilizationPercent => r.GetCommitUtilizationPercent(),
            CaptureMetric.PagingReadsPerSecond when r.PagingReadsPerSecond is { } reads &&
                                                  double.IsFinite(reads) && reads >= 0 => reads,
            CaptureMetric.PrimaryDisk => r.DiskActivePercent,
            CaptureMetric.SecondaryDisk => r.SecondaryDiskName.Length > 0 ? r.SecondaryDiskActivePercent : null,
            CaptureMetric.Network => MachineNetwork(r),
            CaptureMetric.Gpu => r.GpuPercent,
            _ => null
        };
    }

    private static double? MachineNetwork(ResourceSample r)
    {
        return r is { ReceiveBytesPerSecond: { } rx, SendBytesPerSecond: { } tx }
            ? Math.Max(rx, tx) * 8 / 1_000_000
            : null;
    }

    private static double? LatencyValue(CaptureMetric metric, ResourceSample r)
    {
        return metric == CaptureMetric.PrimaryDiskLatency
            ? DiskMilliseconds(r.DiskName, r.DiskResponseSeconds)
            : DiskMilliseconds(r.SecondaryDiskName, r.SecondaryDiskResponseSeconds);
    }

    public static bool IsDiskLatency(CaptureMetric metric)
    {
        return metric is CaptureMetric.PrimaryDiskLatency or CaptureMetric.SecondaryDiskLatency;
    }

    public static bool IsProbeMetric(CaptureMetric metric)
    {
        return metric is CaptureMetric.NetworkProbeLatency or CaptureMetric.NetworkProbeTimeout;
    }

    private static double? DiskMilliseconds(string volume, double? seconds)
    {
        return volume.Length > 0 && seconds * 1000 is { } ms && double.IsFinite(ms) && ms >= 0 ? ms : null;
    }

    private sealed class RuleState(CaptureRuleSetting setting)
    {
        public CaptureRuleSetting Setting { get; } = setting;
        public Run Run { get; } = new();
        public Dictionary<ProcessLifetimeIdentity, Run> ProcessRuns { get; } = [];
        public double? LastFired { get; set; }
        public double? LastFrame { get; set; }
    }

    private sealed class Run
    {
        public List<double> Values { get; } = [];
        public MonitorSample? Peak { get; set; }
        public double PeakValue { get; set; }
        public bool Armed { get; set; } = true;
        public int Below { get; set; }
        public double? Seen { get; set; }
        public string Identity { get; set; } = "";

        public void Break()
        {
            Values.Clear();
            Peak = null;
            PeakValue = 0;
        }
    }
}
