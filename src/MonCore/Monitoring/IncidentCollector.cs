using System.Diagnostics;

namespace MonCore.Monitoring;

/// <summary>
/// Collects one incident window from live samples: a 30-second lead and a 15-second tail around a threshold
/// trigger, or a fixed untriggered duration. Per-process traffic is kept; endpoint flows are not.
/// </summary>
public sealed class IncidentCollector(CaptureRuleSetting rule, bool triggered, int seconds, bool recurring = false)
{
    private const int Lead = 30;
    private const int Tail = 15;
    private readonly Queue<IncidentObservation> _frames = new();

    private readonly CaptureRules? _rules = triggered
        ? new CaptureRules([rule], TimeSpan.FromSeconds(recurring ? Tail + 1 : 0), Environment.ProcessorCount)
        : null;

    private MonitorSample? _previous;
    private SampleKey? _fired;
    private IncidentTrigger? _trigger;
    private double? _firstMoment;

    /// <summary>Records <paramref name="sample"/>; the rules read the uncompacted <paramref name="full"/> sample.</summary>
    /// <returns>True once the window is complete.</returns>
    public bool Observe(MonitorSample sample, MonitorSample full, ServiceFrame? services, ProcessNetworkFrame? network)
    {
        var changes = IncidentTimeline.Changes(_previous, full);
        _previous = full;
        var traffic = network is { AllProcesses: false } observed
            ? observed with { Flows = [], CurrentFlows = null }
            : null;
        var moment = SampleKey.Of(sample);
        _firstMoment ??= moment.Moment;
        if (CaptureHasEnded(moment)) return true;
        TrimLead(moment);
        CaptureTrigger(full, services, network, moment);
        _frames.Enqueue(new IncidentObservation(sample, traffic, traffic?.Owners ?? [], changes?.Started,
            changes?.Stopped));
        TrimFrames();
        return CaptureIsComplete(moment);
    }

    public bool CaptureHasEnded(SampleKey moment)
    {
        return _fired is { } end && moment.Moment > end.Moment + Tail;
    }

    private void TrimLead(SampleKey moment)
    {
        if (!triggered || _fired is not null) return;
        while (_frames.TryPeek(out var oldest) && moment.Moment - SampleKey.Of(oldest.Sample).Moment > Lead)
            _frames.Dequeue();
    }

    private void CaptureTrigger(MonitorSample full, ServiceFrame? services, ProcessNetworkFrame? network,
        SampleKey moment)
    {
        if (_fired is not null && !recurring) return;
        var hit = _rules?.Observe(full, services, network).FirstOrDefault();
        if (hit is null || _fired is not null) return;
        _fired = moment;
        _trigger = new IncidentTrigger(hit.Rule.Metric, hit.Rule.Threshold, hit.Rule.Seconds, hit.Run[^1],
            hit.Rule.Target, hit.Process?.Identity, hit.Process?.Name);
    }

    private void TrimFrames()
    {
        var limit = triggered ? Lead + Tail + 2 : seconds + 1;
        while (_frames.Count > limit) _frames.Dequeue();
    }

    private bool CaptureIsComplete(SampleKey moment)
    {
        return triggered
            ? _fired is { } completed && moment.Moment >= completed.Moment + Tail
            : moment.Moment - _firstMoment!.Value >= seconds - 0.1;
    }

    /// <summary>Returns the window and re-arms a recurring collector; the lead frames stay for the next window.</summary>
    public IncidentRecording? TakeRecording()
    {
        var result = CreateRecording();
        _fired = null;
        _trigger = null;
        return result;
    }

    /// <summary>
    /// The window so far, selecting the trigger moment or the untriggered peak (the last observation if no reading
    /// is valid); null before a triggered window fires.
    /// </summary>
    public IncidentRecording? CreateRecording()
    {
        if (_frames.Count == 0 || (triggered && _fired is null)) return null;
        var observations = _frames.ToArray();
        var metric = ResourceMetric(rule.Metric);
        var peak = _fired is null
            ? IncidentTimeline.Peak([.. observations.Select(item => item.Sample)], metric)
            : null;
        var selected = _fired is { } key
            ? Array.FindIndex(observations, frame => key.Matches(frame.Sample))
            : Array.FindIndex(observations, frame => ReferenceEquals(frame.Sample, peak));
        return new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency, observations,
            metric, selected >= 0 ? selected : observations.Length - 1) { Trigger = _trigger };
    }

    /// <summary>The whole-machine resource a process, application or service capture metric is recorded as.</summary>
    public static CaptureMetric ResourceMetric(CaptureMetric metric)
    {
        return metric switch
        {
            CaptureMetric.Process or CaptureMetric.ApplicationCpu or CaptureMetric.ServiceCpu or
                CaptureMetric.AppNotResponding => CaptureMetric.Cpu,
            CaptureMetric.ApplicationMemory or CaptureMetric.ServiceMemory => CaptureMetric.Memory,
            CaptureMetric.ApplicationNetwork or CaptureMetric.ServiceNetwork => CaptureMetric.Network,
            _ => metric
        };
    }
}
