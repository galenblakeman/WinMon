using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

public sealed class IncidentDiskTraceValidationTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    [Test]
    public void RecordedTraceRequiresBoundedTotalsAndUniqueValidProcesses()
    {
        var process = new IncidentDiskProcess(42, 1, "worker", 2, 2, 1);
        var trace = Recorded(process);
        Assert.That(trace.Valid(), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That((trace with { ObservedOperations = -1 }).Valid(), Is.False);
            Assert.That((trace with { BoundaryOperations = IncidentDiskTrace.MaximumEvents }).Valid(), Is.False);
            Assert.That((trace with { EventsLost = 1 }).Valid(), Is.False);
            Assert.That((trace with { EndUtc = Start.AddSeconds(IncidentDiskTrace.Seconds + 2) }).Valid(), Is.False);
            Assert.That((trace with { Processes = [process, process] }).Valid(), Is.False);
            Assert.That((trace with { Processes = [process with { Name = "bad/name" }] }).Valid(), Is.False);
            Assert.That((trace with { Processes = [process with { ReadBytes = -1 }] }).Valid(), Is.False);
        });
    }

    [Test]
    public void MissingTraceCannotCarryRecordedData()
    {
        var missing = IncidentDiskTrace.Missing("D:", IncidentDiskTraceStatus.Unavailable);
        Assert.That(missing.Valid(), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That((missing with { ObservedOperations = 1, ObservedBytes = 1 }).Valid(), Is.False);
            Assert.That((missing with { StartUtc = Start }).Valid(), Is.False);
            Assert.That((missing with { Volume = "volume" }).Valid(), Is.False);
        });
    }

    private static IncidentDiskTrace Recorded(params IncidentDiskProcess[] processes) =>
        new("D:", IncidentDiskTraceStatus.Recorded, Start, Start.AddSeconds(1),
            4, 8, 0, 0, false, processes);
}
