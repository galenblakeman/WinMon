namespace MonCore.Monitoring;

internal interface IMonitorPerformanceLog
{
    long ActiveGeneration { get; }

    void Record(in SamplePerformanceObservation observation);
    void Record(in DrainPerformanceObservation observation);
    void Record(in DashboardPerformanceObservation observation);
}

internal interface IPerformanceFrameSource
{
    CapturedFrame Capture(SamplingOptions options, ref CollectorPerformanceObservation performance);
}

internal enum CollectorStageOutcome
{
    NotMeasured,
    Available,
    Unavailable
}

internal readonly record struct CollectorPerformanceObservation(
    long ServiceEnumerationTicks,
    CollectorStageOutcome ServiceEnumerationOutcome,
    long CpuTicks,
    CollectorStageOutcome CpuOutcome,
    long ResourceTicks,
    CollectorStageOutcome ResourceOutcome,
    long ConnectionsTicks,
    CollectorStageOutcome ConnectionsOutcome,
    long ServiceTreeTicks,
    CollectorStageOutcome ServiceTreeOutcome);

internal readonly record struct SamplePerformanceObservation(
    long Generation,
    long Timestamp,
    long AttemptId,
    long DueTimestamp,
    long StartedAt,
    long PreviousStartedAt,
    long CapturedAt,
    long CompactedAt,
    CollectorPerformanceObservation Collector,
    int? ProcessCount,
    int? EndpointCount,
    SamplingError? Error,
    bool ScheduleReset);

internal readonly record struct DrainPerformanceObservation(
    long Generation,
    long Timestamp,
    long DrainId,
    long PostedAt,
    long StartedAt,
    long CompletedAt,
    long FirstAttemptId,
    long LastAttemptId,
    long OldestQueuedAt,
    int FrameCount,
    int AttributedFrameCount,
    int UnattributedFrameCount,
    int PendingCount,
    int EvictedFrames,
    int SyntheticGaps,
    long HistoryTicks,
    long SubscriberTicks);

internal readonly record struct DashboardPerformanceObservation(
    long Generation,
    long Timestamp,
    long DrainId,
    long StartedAt,
    long CompletedAt,
    bool IsVisible,
    int ChartType,
    int ActivityTab);
