using MonCore.Monitoring;

namespace MonCore.Headless;

public sealed record HeadlessPerformanceObservation(
    DateTimeOffset StartedAtUtc,
    double ActualDurationSeconds,
    PublishedFrame Latest,
    string Status,
    bool TargetsChanged,
    Dictionary<string, MetricSummary> Metrics,
    PerformanceBucket[] Trend,
    string[] CollectionErrors);

/// <summary>Consumes every retained publication in a bounded performance request.</summary>
public static class HeadlessPerformanceObserver
{
    public static async Task<HeadlessPerformanceObservation> ObserveAsync(HeadlessRuntime runtime,
        PublishedFrame initial, ProcessUsage? process, int durationSeconds, int outputIntervalSeconds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(initial);
        if (durationSeconds <= 0 || outputIntervalSeconds <= 0 || durationSeconds % outputIntervalSeconds != 0)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds));

        var identity = process?.Identity;
        Func<ProcessUsage, bool>? matchesIdentity = null;
        var targetsChanged = false;
        var collectionErrors = new HashSet<string>();
        var aggregate = new PerformanceAggregate(durationSeconds, outputIntervalSeconds);
        var start = runtime.Now;
        var startedAt = runtime.UtcNow;
        aggregate.Add(initial.Frame.Full with { IntervalSeconds = 0 }, null, 0, false);
        var sequence = initial.Sequence;
        var latest = initial;
        var status = "ok";
        var actualDuration = 0d;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(durationSeconds + 2), runtime.Clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            var finished = false;
            while (!finished)
            {
                await runtime.WaitForChangeAsync(sequence, linked.Token).ConfigureAwait(false);
                foreach (var frame in runtime.ReadAfter(sequence))
                {
                    sequence = frame.Sequence;
                    latest = frame;
                    if (frame.Frame.Error is { } error) collectionErrors.Add(error.ToString());
                    var elapsed = runtime.Seconds(start, frame.ObservedAt);
                    actualDuration = Math.Clamp(elapsed, 0, durationSeconds);
                    var sample = frame.Frame.Full;
                    var resources = sample.Resources;
                    var starting = initial.Frame.Full.Resources;
                    targetsChanged |= resources.DiskName != starting.DiskName ||
                                      resources.NetworkId != starting.NetworkId ||
                                      resources.GpuId != starting.GpuId;
                    var current = identity is null ? null : sample.Processes.FirstOrDefault(
                        matchesIdentity ??= p => p.Identity == identity);
                    if (identity is not null && current is null && UsageLedger.IsValid(sample))
                    {
                        status = "notObserved";
                        finished = true;
                        break;
                    }

                    aggregate.Add(sample, current, elapsed, true);
                    if (elapsed >= durationSeconds)
                    {
                        finished = true;
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            status = "incomplete";
            actualDuration = Math.Clamp(runtime.Seconds(start, runtime.Now), 0, durationSeconds);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new HeadlessPerformanceObservation(startedAt, actualDuration, latest, status, targetsChanged,
            aggregate.Summary(), aggregate.Trend(actualDuration), collectionErrors.Order().ToArray());
    }
}
