namespace MonCore.Monitoring;

public enum PinnedProcessState
{
    Present,
    Exited,
    Unavailable,
    NotRecorded
}

public sealed record PinnedProcess(ProcessUsage Usage, PinnedProcessState State);

/// <summary>Pins in insertion order. Individual pins identify one process lifetime.</summary>
public sealed class ProcessPins(ProcessIdentityPolicy? identityPolicy = null)
{
    private readonly ProcessIdentityPolicy _identityPolicy = identityPolicy ?? ProcessIdentityPolicy.Windows;

    private sealed record Pin(ProcessUsage Usage, bool Grouped);

    private readonly List<Pin> _pins = [];

    public int Count(bool grouped)
    {
        return _pins.Count(p => p.Grouped == grouped);
    }

    public bool Contains(ProcessUsage process, bool grouped)
    {
        return _pins.Any(p => Matches(p, process, grouped));
    }

    public SavedProcessPin[] Snapshot()
    {
        return
        [
            .. _pins.Select(pin => new SavedProcessPin(
                pin.Usage.ProcessId, pin.Usage.CreationTicks, pin.Usage.Name, pin.Usage.ImagePath,
                pin.Usage.AppName, pin.Usage.HasAppWindow, pin.Grouped)
            {
                LifetimeDomain = pin.Usage.LifetimeDomain, StartedAtUtc = pin.Usage.StartedAtUtc,
                IdentityPolicyId = _identityPolicy.Id
            })
        ];
    }

    public void Restore(IEnumerable<SavedProcessPin>? saved)
    {
        _pins.Clear();
        // Deserialized preferences can hold nulls that the annotations do not admit.
        // ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract, NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
        foreach (var pin in saved ?? [])
        {
            if (pin is null || !ValidSavedIdentity(pin) ||
                (pin.Grouped && pin.IdentityPolicyId != _identityPolicy.Id)) continue;
            var usage = RestoreUsage(pin);
            if (!Contains(usage, pin.Grouped)) _pins.Add(new Pin(usage, pin.Grouped));
        }
        // ReSharper restore ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract, NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
    }

    private static bool ValidSavedIdentity(SavedProcessPin pin)
    {
        return pin.ProcessId >= 0 && pin.CreationTicks >= 0 &&
               !string.IsNullOrWhiteSpace(pin.Name) && Enum.IsDefined(pin.LifetimeDomain);
    }

    private static ProcessUsage RestoreUsage(SavedProcessPin pin)
    {
        return new ProcessUsage(pin.ProcessId, pin.CreationTicks, pin.Name, 0)
        {
            LifetimeDomain = pin.LifetimeDomain, StartedAtUtc = pin.StartedAtUtc,
            ImagePath = pin.ImagePath ?? "", AppName = pin.AppName ?? "", HasAppWindow = pin.HasAppWindow
        };
    }

    public static SavedProcessPin[] Normalize(IEnumerable<SavedProcessPin>? saved,
        ProcessIdentityPolicy? identityPolicy = null)
    {
        var pins = new ProcessPins(identityPolicy);
        pins.Restore(saved);
        return pins.Snapshot();
    }

    public void Toggle(ProcessUsage process, bool grouped)
    {
        var index = _pins.FindIndex(p => Matches(p, process, grouped));
        if (index >= 0) _pins.RemoveAt(index);
        else _pins.Add(new Pin(process, grouped));
    }

    // The sampling thread receives an immutable snapshot, never the UI-owned list.
    public Func<ProcessUsage, bool>? RetentionSnapshot()
    {
        if (_pins.Count == 0) return null;
        var pins = _pins.ToArray();
        // Compaction asks once per process per sample, so avoid a LINQ enumerator and closure each time.
        return process =>
        {
            // ReSharper disable once LoopCanBeConvertedToQuery
            foreach (var pin in pins)
                if (Matches(pin, process, pin.Grouped))
                    return true;
            return false;
        };
    }

    public PinnedProcess[] Resolve(MonitorSample? newest, IReadOnlyList<ProcessUsage> averages,
        bool grouped, bool historical)
    {
        var result = new List<PinnedProcess>();
        foreach (var pin in _pins)
        {
            if (pin.Grouped != grouped) continue;
            var current = FindObserved(pin, newest, averages, grouped);
            var state = ResolveState(newest, current, historical);
            result.Add(new PinnedProcess(current ?? WithoutReadings(pin.Usage), state));
        }

        return [.. result];
    }

    private ProcessUsage? FindObserved(Pin pin, MonitorSample? newest, IReadOnlyList<ProcessUsage> averages,
        bool grouped)
    {
        var observed = newest?.Processes.FirstOrDefault(p => Matches(pin, p, grouped));
        return observed is null ? null : averages.FirstOrDefault(p => Matches(pin, p, grouped)) ?? observed;
    }

    private static PinnedProcessState ResolveState(MonitorSample? newest, ProcessUsage? current, bool historical)
    {
        if (newest is null || newest.IsGap || (newest.TotalCpuPercent is null && !newest.IndependentProcessReadings))
            return PinnedProcessState.Unavailable;
        if (current is not null) return PinnedProcessState.Present;
        if (historical) return PinnedProcessState.NotRecorded;
        return newest.UnavailableProcesses > 0 ? PinnedProcessState.Unavailable : PinnedProcessState.Exited;
    }

    private static ProcessUsage WithoutReadings(ProcessUsage usage)
    {
        return usage with
        {
            CpuPercent = 0, CpuAvailable = false, GpuPercent = null, GpuMemoryBytes = null,
            WorkingSetBytes = null, PrivateBytes = null,
            IoBytesPerSecond = null, ReadIoBytesPerSecond = null, WriteIoBytesPerSecond = null,
            ThreadCount = null, HandleCount = null
        };
    }

    private bool Matches(Pin pin, ProcessUsage process, bool grouped)
    {
        return pin.Grouped == grouped &&
               (grouped
                   ? _identityPolicy.Comparer.Equals(_identityPolicy.ExecutableKey(pin.Usage),
                       _identityPolicy.ExecutableKey(process))
                   : pin.Usage.Identity == process.Identity);
    }
}
