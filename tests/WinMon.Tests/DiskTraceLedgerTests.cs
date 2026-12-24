using System.Diagnostics;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

[TestFixture]
public sealed class DiskTraceLedgerTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddDays(1);

    [Test]
    public void MatchesIssuedIoAndSeparatesUnknownBoundaryAndOtherVolumeRequests()
    {
        var ledger = new DiskTraceLedger(2, 1000, 4000);
        ledger.ProcessStarted(12, 1, @"C:\apps\builder.exe", At(1), true);
        ledger.Issued(101, 12, 30, At(10), false);
        ledger.Completed(101, 30, 2, 1100, 80, At(14), 4, false);
        ledger.Issued(102, 12, 30, At(20), true);
        ledger.Completed(102, 30, 2, 4800, 200, At(24), 4, true);
        ledger.Completed(104, 30, 2, 4900, 200, At(26), 4, true);
        ledger.Completed(105, 30, 2, 5000, 7, At(26), 4, true);
        ledger.Completed(106, 30, 3, 1100, 80, At(26), 4, false);
        ledger.Completed(107, 30, 2, 1100, 64, At(30), 4, false);
        ledger.Issued(108, 12, 30, At(20), false);
        ledger.Completed(108, 31, 2, 1100, 16, At(30), 10, false);

        var result = ledger.Finish("C:", Start, Start.AddSeconds(8), 0, false);
        Assert.Multiple(() =>
        {
            Assert.That(result.ObservedOperations, Is.EqualTo(4));
            Assert.That(result.ObservedBytes, Is.EqualTo(360));
            Assert.That(result.BoundaryOperations, Is.EqualTo(1));
            Assert.That(result.Processes,
                Is.EqualTo(new[] { new IncidentDiskProcess(12, 1, "builder.exe", 2, 80, 200) }));
        });
    }

    [Test]
    public void PidReuseDoesNotRenameAnIssuedRequestAndLostEventsWithholdAttribution()
    {
        var ledger = new DiskTraceLedger(1, 0, 1000);
        ledger.ProcessStarted(7, 30, "first.exe", At(1), true);
        ledger.Issued(15, 7, 13, At(10), false);
        ledger.ProcessStarted(7, 31, "second.exe", At(15), false);
        ledger.ProcessStopped(7, 30, At(16));
        ledger.Issued(16, 7, 14, At(20), false);
        ledger.Completed(15, 13, 1, 0, 10, At(30), 20, false);
        ledger.Completed(16, 14, 1, 0, 20, At(31), 11, false);
        var clean = ledger.Finish("C:", Start, Start.AddSeconds(8), 0, false);
        var lost = ledger.Finish("C:", Start, Start.AddSeconds(8), 3, false);
        Assert.Multiple(() =>
        {
            Assert.That(clean.Processes.Select(row => (row.Lifetime, row.Name)),
                Is.EqualTo(new[] { (2L, "second.exe"), (1L, "first.exe") }));
            Assert.That(lost.ObservedOperations, Is.EqualTo(2));
            Assert.That(lost.ObservedBytes, Is.EqualTo(30));
            Assert.That(lost.Processes, Is.Empty);
            Assert.That(lost.EventsLost, Is.EqualTo(3));
        });
    }

    [Test]
    public void EventBudgetStopsAdmissionAndSignalsTheCollector()
    {
        var ledger = new DiskTraceLedger(1, 0, 1000);
        for (var index = 0; index < IncidentDiskTrace.MaximumEvents; index++) ledger.CountEvent();
        ledger.Completed(1, 2, 1, 0, 10, At(30), 3, false);
        var report = ledger.Finish("C:", Start, Start.AddSeconds(1), 0, true);
        Assert.Multiple(() =>
        {
            Assert.That(ledger.Limit.Task.IsCompletedSuccessfully, Is.True);
            Assert.That(report.LimitsReached, Is.True);
            Assert.That(report.ObservedOperations, Is.Zero);
        });
    }

    [Test]
    public void InvalidProcessNamesAreNotAdmittedToAttribution()
    {
        var ledger = new DiskTraceLedger(1, 0, 1000);
        ledger.ProcessStarted(7, 1, "bad\nname.exe", At(1), true);
        ledger.Issued(1, 7, 3, At(2), false);
        ledger.Completed(1, 3, 1, 0, 10, At(3), 1, false);
        var result = ledger.Finish("C:", Start, Start.AddSeconds(1), 0, false);
        Assert.That(result.Processes, Is.Empty);
        Assert.That(result.ObservedOperations, Is.EqualTo(1));
    }

    [Test]
    public void OwnerBudgetIsReportedWithoutAdmittingAnotherProcess()
    {
        var ledger = new DiskTraceLedger(1, 0, 1000);
        for (var pid = 1; pid <= 8193; pid++)
            ledger.ProcessStarted(pid, 1, "worker.exe", At(1), true);
        ledger.Issued(1, 8193, 3, At(2), false);
        ledger.Completed(1, 3, 1, 0, 10, At(3), 1, false);
        var result = ledger.Finish("C:", Start, Start.AddSeconds(1), 0, false);
        Assert.That(result.LimitsReached, Is.True);
        Assert.That(result.Processes, Is.Empty);
        Assert.That(result.ObservedOperations, Is.EqualTo(1));
    }

    [Test]
    public void TraceWindowIncludesBothEndsAndCanBeClosedEarly()
    {
        var window = new DiskTraceWindow(At(10), At(50));
        Assert.That(new[] { 9, 10, 30, 50, 51 }.Select(time => window.Contains(At(time))),
            Is.EqualTo(new[] { false, true, true, true, false }));
        window.Close(At(30));
        Assert.That(new[] { 10, 30, 31, 50 }.Select(time => window.Contains(At(time))),
            Is.EqualTo(new[] { true, true, false, false }));
    }

    private static long At(int milliseconds)
    {
        return Stopwatch.Frequency * milliseconds / 1000;
    }
}
