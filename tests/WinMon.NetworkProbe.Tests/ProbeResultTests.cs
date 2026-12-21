using NUnit.Framework;

namespace WinMon.NetworkProbe.Tests;

[TestFixture]
public sealed class ProbeResultTests
{
    private static readonly CaptureSnapshot CompleteCapture = new([
        new(42, 100, true, false, true, 30),
        new(42, 100, true, false, false, 60),
        new(42, 100, true, true, true, 30),
        new(42, 100, true, true, false, 60),
        new(42, 100, false, false, true, 20),
        new(42, 100, false, false, false, 40),
        new(42, 100, false, true, true, 20),
        new(42, 100, false, true, false, 40)
    ], 0, 0, 0, 0, 8, 0, 0, 0, 0, 0);

    [Test]
    public void CapturePassesWithAllByteCountsAndNoCaptureErrors()
    {
        Assert.That(Program.CapturePassed(true, CompleteCapture, CompletePhases()), Is.True);
    }

    [TestCase("active-session")]
    [TestCase("lost-events")]
    [TestCase("lost-realtime-buffers")]
    [TestCase("pid-mismatch")]
    [TestCase("unattributed-events")]
    [TestCase("unsupported-events")]
    [TestCase("missing-kind")]
    public void CaptureFailsWhenTraceAccountingIsIncomplete(string failure)
    {
        var snapshot = failure switch
        {
            "lost-events" => CompleteCapture with { EventsLost = 1 },
            "lost-realtime-buffers" => CompleteCapture with { RealTimeBuffersLost = 1 },
            "pid-mismatch" => CompleteCapture with { PayloadPidMismatches = 1 },
            "unattributed-events" => CompleteCapture with { UnattributedWorkerEvents = 1 },
            "unsupported-events" => CompleteCapture with { UnsupportedWorkerEvents = 1 },
            "missing-kind" => CompleteCapture with { PayloadKindsChecked = 7 },
            _ => CompleteCapture
        };

        Assert.That(Program.CapturePassed(failure != "active-session", snapshot, CompletePhases()), Is.False);
    }

    [Test]
    public void CaptureFailsWhenLateWorkerBytesExceedTheMatchingPhaseTotals()
    {
        var final = CompleteCapture with
        {
            Rows = [.. CompleteCapture.Rows, new(42, 100, false, true, false, 1024)]
        };

        Assert.That(Program.CapturePassed(true, final, CompletePhases()), Is.False);
    }

    [Test]
    public async Task TracedIdleReportsOnlyTheLossDuringItsInterval()
    {
        var readings = new Queue<TraceLoss>([new(7, 11), new(10, 13)]);

        var phase = await Program.IdleAsync("idle-with-trace", CancellationToken.None, readings.Dequeue);

        Assert.Multiple(() =>
        {
            Assert.That(phase.EventsLost, Is.EqualTo(3));
            Assert.That(phase.RealTimeBuffersLost, Is.EqualTo(2));
        });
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

    private static PhaseResult[] CompletePhases()
    {
        return SocketWorkload.Scenarios.Select(scenario => scenario.Name).Select(scenario =>
            new PhaseResult(scenario, new WorkloadResult(scenario, 10, 20, null), 10, 20, 0, 0,
                new PerformanceReading(0, 0, 0, 0))).ToArray();
    }
}
