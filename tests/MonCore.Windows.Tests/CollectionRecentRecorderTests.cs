using System.Diagnostics;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.CollectionService;

namespace MonCore.Windows.Tests;

public sealed class CollectionRecentRecorderTests
{
    private sealed class Clock : TimeProvider
    {
        internal long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    [Test]
    public async Task RecentSnapshotIsResourceOnlyRollingAndRestoredWithoutConsumingIt()
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.Recent-");
        try
        {
            var path = Path.Combine(folder.FullName, "recent.bin");
            var clock = new Clock();
            var recorder = new CollectionRecentRecorder(path, clock);
            var now = DateTimeOffset.Now;
            var stamp = Stopwatch.GetTimestamp();
            for (var index = 0; index <= 1810; index++)
            {
                clock.Seconds = index * 2;
                recorder.Record(new MonitorSample(now.AddSeconds(-3620 + index * 2), 40,
                    [new ProcessUsage(123, 123, "must-not-persist", 10)], 0, false,
                    stamp + (index * 2 - 3620) * Stopwatch.Frequency) { IntervalSeconds = 2 });
            }
            await recorder.FlushAsync();
            var restored = RestartHistory.ReadNormal(path, RestartClock.System, now, 3600, consume: false);
            Assert.Multiple(() =>
            {
                Assert.That(restored, Is.Not.Null);
                Assert.That(restored!.Value.Samples, Has.Count.EqualTo(1800));
                Assert.That(restored.Value.Samples.All(s => s.ResourceOnly && s.Processes.Count == 0), Is.True);
                Assert.That(restored.Value.Samples[^1].Timestamp, Is.EqualTo(now));
                Assert.That(File.Exists(path), Is.True);
            });
            var restarted = new CollectionRecentRecorder(path, clock);
            restarted.Record(new MonitorSample(now.AddSeconds(2), 45, [], 0, true,
                stamp + 2 * Stopwatch.Frequency));
            await restarted.FlushAsync();
            var second = RestartHistory.ReadNormal(path, RestartClock.System, now.AddSeconds(2), 3600, consume: false);
            Assert.That(second!.Value.Samples[^1].IsGap, Is.True);
            Assert.That(second.Value.Samples.Count, Is.GreaterThan(1700));
        }
        finally { folder.Delete(true); }
    }

    [Test]
    public async Task FailedCheckpointReportsFailureAndCanRecoverOnALaterWrite()
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.RecentFailure-");
        try
        {
            var blocked = Path.Combine(folder.FullName, "blocked");
            File.WriteAllText(blocked, "not a directory");
            var clock = new Clock();
            var recorder = new CollectionRecentRecorder(Path.Combine(blocked, "recent.bin"), clock);
            var sample = new MonitorSample(DateTimeOffset.Now, 40, [], 0, false, Stopwatch.GetTimestamp()) { IntervalSeconds = 2 };
            recorder.Record(sample);
            Assert.That(async () => await recorder.FlushAsync(), Throws.TypeOf<IOException>());
            Assert.That(recorder.CheckpointFailed, Is.True);
            File.Delete(blocked);
            Directory.CreateDirectory(blocked);
            clock.Seconds = 8;
            recorder.Record(sample);
            await recorder.FlushAsync();
            Assert.That(recorder.CheckpointFailed, Is.False);
        }
        finally { folder.Delete(true); }
    }
}
