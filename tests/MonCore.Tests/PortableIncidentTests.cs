using System.Diagnostics;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[Category("Integration")]
public sealed class PortableIncidentTests
{
    [Test]
    public void NativeExecSegmentsRoundTripWithoutBorrowingEarlierExecutableRates()
    {
        var old = new ProcessUsage(42, 100, "old", 10)
        { LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds, ImagePath = "/old" };
        var current = old with { Name = "new", ImagePath = "/new" };
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 10, [current], 0, MonotonicTimestamp: Stopwatch.Frequency);
        var network = new ProcessNetworkFrame(100, 100, ProcessNetworkQuality.Incomplete,
        [
            new(42, 100, 100, 100, 9, 9) { LifetimeDomain = old.LifetimeDomain, ImagePath = old.ImagePath, ExecutableUuid = Guid.NewGuid(), IsCurrent = false },
            new(42, 100, 200, 200, 2, 3) { LifetimeDomain = current.LifetimeDomain, ImagePath = current.ImagePath, ExecutableUuid = Guid.NewGuid(), IsCurrent = true }
        ]) { ObservationSessionId = Guid.NewGuid(), Owners = [old, current] };
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mmincident");
        try
        {
            new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
                [new(sample, network, [old, current], null, null)], CaptureMetric.Network, 0).Save(file);
            var saved = IncidentRecording.Load(file).Observations.Single();
            var capture = new ConnectionCapture(saved.Sample, null, saved.Owners, saved.Network);
            var rows = IncidentTimeline.ProcessReadings(saved.Sample, CaptureMetric.Network, capture);
            Assert.That(rows.Single(row => row.Process.ImagePath == "/old").Value, Is.Null);
            Assert.That(rows.Single(row => row.Process.ImagePath == "/new").Value, Is.EqualTo(5));
            var comparison = IncidentTimeline.Compare([saved.Sample], saved.Sample, CaptureMetric.Network,
                new Dictionary<SampleKey, ConnectionCapture> { [SampleKey.Of(saved.Sample)] = capture });
            Assert.That(comparison.Processes, Has.Count.EqualTo(2));
        }
        finally { File.Delete(file); }
    }
}
