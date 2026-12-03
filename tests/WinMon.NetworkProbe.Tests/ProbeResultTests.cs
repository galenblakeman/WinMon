using NUnit.Framework;

namespace WinMon.NetworkProbe.Tests;

[TestFixture]
public sealed class ProbeResultTests
{
    private static readonly CaptureSnapshot CompleteCapture = new([], 0, 0, 0, 0, 8, 0, 0, 0, 0);

    [Test]
    public void CapturePassesWithAllByteCountsAndNoCaptureErrors()
    {
        Assert.That(Program.CapturePassed(true, CompleteCapture, CompletePhases()), Is.True);
    }

    [TestCase("active-session")]
    [TestCase("lost-events")]
    [TestCase("pid-mismatch")]
    [TestCase("unattributed-events")]
    [TestCase("unsupported-events")]
    [TestCase("missing-kind")]
    public void CaptureFailsWhenTraceAccountingIsIncomplete(string failure)
    {
        var snapshot = failure switch
        {
            "lost-events" => CompleteCapture with { EventsLost = 1 },
            "pid-mismatch" => CompleteCapture with { PayloadPidMismatches = 1 },
            "unattributed-events" => CompleteCapture with { UnattributedWorkerEvents = 1 },
            "unsupported-events" => CompleteCapture with { UnsupportedWorkerEvents = 1 },
            "missing-kind" => CompleteCapture with { PayloadKindsChecked = 7 },
            _ => CompleteCapture
        };

        Assert.That(Program.CapturePassed(failure != "active-session", snapshot, CompletePhases()), Is.False);
    }

    [TestCase("skipped")]
    [TestCase("sent")]
    [TestCase("received")]
    public void CaptureFailsWhenAWorkloadIsSkippedOrItsPayloadDoesNotMatch(string failure)
    {
        var phases = CompletePhases();
        var first = phases[0];
        phases[0] = failure switch
        {
            "skipped" => first with { Workload = first.Workload! with { Skipped = "unavailable" } },
            "sent" => first with { ObservedSent = first.ObservedSent - 1 },
            "received" => first with { ObservedReceived = first.ObservedReceived - 1 },
            _ => throw new AssertionException("Unknown workload result.")
        };

        Assert.That(Program.CapturePassed(true, CompleteCapture, phases), Is.False);
    }

    private static PhaseResult[] CompletePhases() => SocketWorkload.Scenarios.Select(scenario =>
        new PhaseResult(scenario, new WorkloadResult(scenario, 10, 20, null), 10, 20, 0,
            new PerformanceReading(0, 0, 0, 0))).ToArray();
}
