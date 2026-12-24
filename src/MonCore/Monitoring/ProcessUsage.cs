using System.Text.Json.Serialization;

namespace MonCore.Monitoring;

/// <summary>
/// Describes CPU consumed by a process during one sampling interval.
/// </summary>
/// <param name="ProcessId">Identifies the process for the sampled interval.</param>
/// <param name="CreationTicks">Legacy name for the opaque lifetime start token; its units are defined by LifetimeDomain.</param>
/// <param name="Name">Provides the executable name captured during the sample.</param>
/// <param name="CpuPercent">Provides CPU consumed as a percentage of total machine capacity.</param>
public sealed record ProcessUsage(
    int ProcessId,
    long CreationTicks,
    string Name,
    double CpuPercent,
    ulong? WorkingSetBytes = null,
    double? IoBytesPerSecond = null)
{
    /// <summary>Clock domain of the opaque start token. Existing Windows constructors preserve FILETIME identity.</summary>
    public ProcessLifetimeDomain LifetimeDomain { get; init; } = ProcessLifetimeIdentity.WindowsFileTime;

    public ProcessLifetimeIdentity Identity => new(ProcessId, CreationTicks, LifetimeDomain);

    /// <summary>Optional UTC timestamp for display. Never infer time units from an opaque identity token.</summary>
    public DateTimeOffset? StartedAtUtc { get; init; }

    /// <summary>False when this interval lacks CPU attribution. CpuPercent then holds a legacy placeholder, not zero usage.</summary>
    public bool CpuAvailable { get; init; } = true;

    public double? ObservedCpuPercent => CpuAvailable ? CpuPercent : null;

    /// <summary>Process read I/O across files, network and devices, in bytes per second.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ReadIoBytesPerSecond { get; init; }

    /// <summary>Process write I/O across files, network and devices, in bytes per second.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? WriteIoBytesPerSecond { get; init; }

    /// <summary>Observed parent PID; ancestry must also be checked against process creation times.</summary>
    public int ParentProcessId { get; init; }

    /// <summary>Number of threads at the latest observation, or null when unavailable.</summary>
    public long? ThreadCount { get; init; }

    /// <summary>Number of open handles at the latest observation, or null when unavailable.</summary>
    public long? HandleCount { get; init; }

    /// <summary>Busiest GPU engine utilization for this process interval; null means unavailable.</summary>
    public double? GpuPercent { get; init; }

    public string GpuEngine { get; init; } = "";
    public string GpuId { get; init; } = "";

    /// <summary>Memory in use on the monitored GPU at the latest observation, or null when unavailable.</summary>
    /// <remarks>On integrated graphics this is system memory.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ulong? GpuMemoryBytes { get; init; }

    /// <summary>Private committed memory; summed for groups because shared pages make working sets overlap.</summary>
    public ulong? PrivateBytes { get; init; }

    /// <summary>Full executable path, or empty when it could not be read; groups processes by executable.</summary>
    public string ImagePath { get; init; } = "";

    /// <summary>Friendly application description from executable version information, when available.</summary>
    public string AppName { get; init; } = "";

    /// <summary>Product name from executable version information, when available.</summary>
    public string ProductName { get; init; } = "";

    /// <summary>Publisher from executable company metadata, when available; not a verified signing identity.</summary>
    public string Publisher { get; init; } = "";

    /// <summary>Whether a visible, unowned top-level window was observed at sampling time; null when unavailable.</summary>
    public bool? HasAppWindow { get; init; }

    /// <summary>Whether a visible window had stopped handling input at sampling time; false when unknown.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NotResponding { get; init; }

    // Keep later background observations too, so compaction cannot leave an old App label in the averaging window.
    public bool HasHadAppWindow { get; init; }

    /// <summary>Processes a grouped row represents; 1 for an individual process.</summary>
    public int MemberCount { get; init; } = 1;

    /// <summary>Process IDs a grouped row represents, lowest first; empty for an individual process.</summary>
    public IReadOnlyList<int> MemberIds { get; init; } = [];

    /// <summary>File version from executable metadata, when available.</summary>
    public string FileVersion { get; init; } = "";

    /// <summary>Product version from executable metadata, when available.</summary>
    public string ProductVersion { get; init; } = "";
}
