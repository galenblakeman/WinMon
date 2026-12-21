using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using MonCore.Monitoring;

namespace WinMon.Diagnostics;

internal sealed partial class PerformanceRecorder
{
    public void Record(in SamplePerformanceObservation observation)
    {
        // The collector thread is the only caller, so it alone advances the GC baseline.
        var run = Volatile.Read(ref _active);
        if (run is null || run.Generation != observation.Generation) return;
        Offer(observation.Generation, observation.Timestamp,
            new QueuedObservation(observation, Gc: run.TakeGcDelta()));
    }

    internal void Record(in CheckpointPerformanceObservation observation)
    {
        Offer(observation.Generation, observation.Timestamp, new QueuedObservation(Checkpoint: observation));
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
        DashboardPerformanceObservation? Dashboard = null,
        GcDelta? Gc = null,
        CheckpointPerformanceObservation? Checkpoint = null)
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
                    serviceTree = Stage(sample.Collector.ServiceTreeTicks, sample.Collector.ServiceTreeOutcome),
                    gc = Gc is { } gc
                        ? new
                        {
                            pauseMs = gc.Pause.TotalMilliseconds, gen0Collections = gc.Gen0, gen1Collections = gc.Gen1,
                            gen2Collections = gc.Gen2, allocatedBytes = gc.AllocatedBytes
                        }
                        : null
                });

            if (Checkpoint is { } checkpoint)
                return JsonSerializer.SerializeToUtf8Bytes(new
                {
                    kind = "checkpoint", elapsedMs = Between(start, checkpoint.Timestamp), droppedRecords,
                    snapshotMs = Between(checkpoint.StartedAt, checkpoint.SnapshotAt),
                    queueWaitMs = Between(checkpoint.SnapshotAt, checkpoint.SaveStartedAt),
                    saveMs = Between(checkpoint.SaveStartedAt, checkpoint.CompletedAt),
                    sampleCount = checkpoint.SampleCount, saved = checkpoint.Saved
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

    /// <summary>Garbage collection since the previous sample record, for matching pauses to dispatcher waits.</summary>
    private readonly record struct GcDelta(TimeSpan Pause, int Gen0, int Gen1, int Gen2, long AllocatedBytes)
    {
        internal static GcDelta Totals() => new(GC.GetTotalPauseDuration(), GC.CollectionCount(0),
            GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalAllocatedBytes());

        internal GcDelta Since(GcDelta earlier) => new(Pause - earlier.Pause, Gen0 - earlier.Gen0,
            Gen1 - earlier.Gen1, Gen2 - earlier.Gen2, AllocatedBytes - earlier.AllocatedBytes);
    }
}

/// <summary>One detailed-history checkpoint: the UI-thread snapshot, then the save on the file worker.</summary>
internal readonly record struct CheckpointPerformanceObservation(
    long Generation,
    long Timestamp,
    long StartedAt,
    long SnapshotAt,
    long SaveStartedAt,
    long CompletedAt,
    int SampleCount,
    bool Saved);
