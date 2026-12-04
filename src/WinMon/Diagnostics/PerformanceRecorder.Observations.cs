using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using MonCore.Monitoring;

namespace WinMon.Diagnostics;

internal sealed partial class PerformanceRecorder
{
    public void Record(in SamplePerformanceObservation observation)
    {
        Offer(observation.Generation, observation.Timestamp, new QueuedObservation(observation));
    }

    public void Record(in DrainPerformanceObservation observation)
    {
        Offer(observation.Generation, observation.Timestamp, new QueuedObservation(Drain: observation));
    }

    public void Record(in DashboardPerformanceObservation observation)
    {
        Offer(observation.Generation, observation.Timestamp, new QueuedObservation(Dashboard: observation));
    }

    private void Offer(long generation, long timestamp, in QueuedObservation record)
    {
        var run = Volatile.Read(ref _active);
        if (run is null || run.Generation != generation || timestamp > run.DeadlineAt) return;
        if (!run.Queue.Writer.TryWrite(record) && ReferenceEquals(run, Volatile.Read(ref _active)))
            Interlocked.Increment(ref run.Dropped);
    }

    private readonly record struct QueuedObservation(
        SamplePerformanceObservation? Sample = null,
        DrainPerformanceObservation? Drain = null,
        DashboardPerformanceObservation? Dashboard = null)
    {
        internal byte[] Serialize(long start, long droppedRecords)
        {
            if (Sample is { } sample)
                return JsonSerializer.SerializeToUtf8Bytes(new
                {
                    kind = "sample", elapsedMs = Between(start, sample.Timestamp), droppedRecords,
                    attemptId = sample.AttemptId, startLatenessMs = Between(sample.DueTimestamp, sample.StartedAt),
                    startIntervalMs = Between(sample.PreviousStartedAt, sample.StartedAt),
                    captureMs = Between(sample.StartedAt, sample.CapturedAt),
                    compactionMs = Between(sample.CapturedAt, sample.CompactedAt),
                    processCount = sample.ProcessCount, endpointCount = sample.EndpointCount,
                    outcome = sample.Error?.ToString() ?? "Captured", scheduleReset = sample.ScheduleReset,
                    serviceEnumeration = Stage(sample.Collector.ServiceEnumerationTicks,
                        sample.Collector.ServiceEnumerationOutcome),
                    cpuProcess = Stage(sample.Collector.CpuTicks, sample.Collector.CpuOutcome),
                    systemResources = Stage(sample.Collector.ResourceTicks, sample.Collector.ResourceOutcome),
                    endpointEnumeration = Stage(sample.Collector.ConnectionsTicks, sample.Collector.ConnectionsOutcome),
                    serviceTree = Stage(sample.Collector.ServiceTreeTicks, sample.Collector.ServiceTreeOutcome)
                });

            if (Drain is { } drain)
                return JsonSerializer.SerializeToUtf8Bytes(new
                {
                    kind = "drain", elapsedMs = Between(start, drain.Timestamp), droppedRecords,
                    drainId = drain.DrainId, dispatchWaitMs = Between(drain.PostedAt, drain.StartedAt),
                    callbackMs = Between(drain.StartedAt, drain.CompletedAt),
                    firstAttemptId = Positive(drain.FirstAttemptId), lastAttemptId = Positive(drain.LastAttemptId),
                    queueAgeMs = Between(drain.OldestQueuedAt, drain.StartedAt), frameCount = drain.FrameCount,
                    attributedFrames = drain.AttributedFrameCount, unattributedFrames = drain.UnattributedFrameCount,
                    pendingFrames = drain.PendingCount, evictedFrames = drain.EvictedFrames,
                    syntheticGaps = drain.SyntheticGaps, historyMs = Milliseconds(drain.HistoryTicks),
                    subscriberMs = Milliseconds(drain.SubscriberTicks)
                });

            var dashboard = Dashboard.GetValueOrDefault();
            return JsonSerializer.SerializeToUtf8Bytes(new
            {
                kind = "dashboard", elapsedMs = Between(start, dashboard.Timestamp), droppedRecords,
                drainId = dashboard.DrainId, refreshMs = Between(dashboard.StartedAt, dashboard.CompletedAt),
                visible = dashboard.IsVisible, chartType = dashboard.IsVisible ? (int?)dashboard.ChartType : null,
                activityTab = dashboard.IsVisible ? (int?)dashboard.ActivityTab : null
            });
        }

        private static object? Stage(long ticks, CollectorStageOutcome outcome)
        {
            return outcome == CollectorStageOutcome.NotMeasured
                ? null
                : new { durationMs = Milliseconds(ticks), outcome = outcome.ToString() };
        }

        private static double? Between(long from, long to)
        {
            return from > 0 && to > 0 ? Milliseconds(to - from) : null;
        }

        private static double Milliseconds(long ticks)
        {
            return ticks * (1000d / Stopwatch.Frequency);
        }

        private static long? Positive(long value)
        {
            return value > 0 ? value : null;
        }
    }
}