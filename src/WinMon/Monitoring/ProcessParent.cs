using MonCore.Monitoring;

namespace WinMon.Monitoring;

/// <summary>What one sample proves about the process that started another.</summary>
/// <param name="Process">The running parent, or null when it exited or cannot be identified.</param>
/// <param name="Exited">True when the sample proves the parent is no longer running.</param>
internal readonly record struct ProcessParent(ProcessUsage? Process, bool Exited)
{
    /// <summary>Finds the parent of <paramref name="child" /> without accepting a later process that reused its PID.</summary>
    /// <remarks>
    ///     Windows keeps the parent's PID after the parent exits, so a match counts only when it was created before the
    ///     child. A full sample lists every process, which makes a missing PID proof of exit; a compacted one does not.
    /// </remarks>
    internal static ProcessParent Find(ProcessUsage child, MonitorSample? sample)
    {
        if (sample is null || sample.IsGap || child.ParentProcessId <= 0) return default;
        var candidate = sample.Processes.FirstOrDefault(process => process.ProcessId == child.ParentProcessId);
        if (candidate is null) return new ProcessParent(null, sample is { CompactedProcesses: 0, ResourceOnly: false });
        if (!Comparable(candidate, child)) return default;
        return Started(candidate, child) ? new ProcessParent(candidate, false) : new ProcessParent(null, true);
    }

    /// <summary>Whether <paramref name="candidate" />, which has the parent's PID, is the process that started the child.</summary>
    internal static bool Started(ProcessUsage candidate, ProcessUsage child) =>
        Comparable(candidate, child) && candidate.CreationTicks < child.CreationTicks;

    private static bool Comparable(ProcessUsage candidate, ProcessUsage child) =>
        child.CreationTicks > 0 && candidate.CreationTicks > 0 && candidate.LifetimeDomain == child.LifetimeDomain;
}
