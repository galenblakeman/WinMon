using MonCore.Monitoring;

namespace MonCore.Windows.Monitoring;

/// <summary>Bounded events from one Windows log, with how far back that log reaches.</summary>
public sealed record WindowsLogEventResult(
    IReadOnlyList<IncidentEvent> Events,
    IncidentEventLogCoverage Coverage,
    bool LimitReached,
    DateTimeOffset? OldestRetainedEvent);

/// <summary>The app failures and system problems read for one reliability period.</summary>
public sealed record ReliabilityEventResult(WindowsLogEventResult Application, WindowsLogEventResult System);
