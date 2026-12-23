using System.Diagnostics;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.CollectionService;

namespace MonCore.Windows.Tests;

[NUnit.Framework.Category("Integration")]
public sealed class CollectionRecentRecorderTests
{
    private sealed class Clock : TimeProvider
    {
        internal long Seconds;
        internal DateTimeOffset? Now;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
        public override DateTimeOffset GetUtcNow() => Now ?? base.GetUtcNow();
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
                    stamp + (index * 2 - 3620) * Stopwatch.Frequency)
                {
                    IntervalSeconds = 2,
                    Resources = new ResourceSample { SecondaryDiskName = "D:", SecondaryDiskActivePercent = 0 }
                });
            }
            await recorder.FlushAsync();
            var restored = RestartHistory.ReadNormal(path, RestartClock.System, now, 3600, consume: false);
            Assert.Multiple(() =>
            {
                Assert.That(restored, Is.Not.Null);
                Assert.That(restored!.Value.Samples, Has.Count.EqualTo(1800));
                Assert.That(restored.Value.Samples.All(s => s.ResourceOnly && s.Processes.Count == 0), Is.True);
                Assert.That(restored.Value.Samples[^1].Timestamp, Is.EqualTo(now));
                Assert.That(restored.Value.Samples[^1].Resources.SecondaryDiskName, Is.EqualTo("D:"));
                Assert.That(restored.Value.Samples[^1].Resources.SecondaryDiskActivePercent, Is.Zero);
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
    [TestCase(false)]
    [TestCase(true)]
    public async Task RejectedSnapshotSurvivesRecordingFlushAndRestart(bool unknownVersion)
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.RecentRejected-");
        try
        {
            var path = Path.Combine(folder.FullName, "recent.bin");
            if (unknownVersion)
            {
                Assert.That(RestartHistory.SaveNormal(path, "test", [Reading(DateTimeOffset.UtcNow)],
                    RestartClock.System), Is.True);
                using var stream = File.OpenWrite(path);
                stream.Position = 4;
                using var writer = new BinaryWriter(stream);
                writer.Write(RestartHistory.FormatVersion + 1);
            }
            else File.WriteAllText(path, "rejected history");
            var original = File.ReadAllBytes(path);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var recorder = new CollectionRecentRecorder(path, TimeProvider.System);
                recorder.Record(Reading(DateTimeOffset.UtcNow));
                Assert.That(async () => await recorder.FlushAsync(), Throws.TypeOf<IOException>());
                Assert.That(recorder.CheckpointFailed, Is.True);
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
            }
            File.Delete(path); // Explicit clear permits the next service session to record again.
            var cleared = new CollectionRecentRecorder(path, TimeProvider.System);
            cleared.Record(Reading(DateTimeOffset.UtcNow));
            await cleared.FlushAsync();
            Assert.That(cleared.CheckpointFailed, Is.False);
        }
        finally { folder.Delete(true); }
    }

    [Test]
    public async Task ExpiredValidSnapshotCanBeReplaced()
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.RecentExpired-");
        try
        {
            var path = Path.Combine(folder.FullName, "recent.bin");
            Assert.That(RestartHistory.SaveNormal(path, "test", [Reading(DateTimeOffset.UtcNow.AddHours(-2))],
                RestartClock.System), Is.True);
            var recorder = new CollectionRecentRecorder(path, TimeProvider.System);
            var latest = Reading(DateTimeOffset.UtcNow);
            recorder.Record(latest);
            await recorder.FlushAsync();
            var restored = RestartHistory.ReadNormal(path, RestartClock.System, DateTimeOffset.UtcNow, 3600, false);
            Assert.That(restored!.Value.Samples.Select(sample => sample.Timestamp), Is.EqualTo(new[] { latest.Timestamp }));
        }
        finally { folder.Delete(true); }
    }

    [Test]
    public async Task SnapshotNewerThanTheClockWaitsForTheClockAndIsThenReplaced()
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.RecentFuture-");
        try
        {
            var path = Path.Combine(folder.FullName, "recent.bin");
            var saved = DateTimeOffset.UtcNow;
            Assert.That(RestartHistory.SaveNormal(path, "test", [Reading(saved)], RestartClock.System), Is.True);
            var original = File.ReadAllBytes(path);
            var clock = new Clock { Now = saved.AddMinutes(-10) };
            var recorder = new CollectionRecentRecorder(path, clock);
            recorder.Record(Reading(saved.AddMinutes(-10)));
            await recorder.FlushAsync();
            Assert.That(recorder.CheckpointFailed, Is.False);
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));

            clock.Now = saved.AddSeconds(2);
            clock.Seconds = 10;
            var latest = Reading(saved.AddSeconds(2));
            recorder.Record(latest);
            await recorder.FlushAsync();
            var restored = RestartHistory.ReadNormal(path, RestartClock.System, saved.AddSeconds(2), 3600, false);
            Assert.That(restored!.Value.Samples[^1].Timestamp, Is.EqualTo(latest.Timestamp));
        }
        finally { folder.Delete(true); }
    }

    [Test]
    public async Task StartupCleansOnlyAbandonedTemporariesAndKeepsTheCheckpoint()
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.RecentTemporary-");
        try
        {
            var path = Path.Combine(folder.FullName, "recent.bin");
            Assert.That(RestartHistory.SaveNormal(path, "test", [Reading(DateTimeOffset.UtcNow)],
                RestartClock.System), Is.True);
            var original = File.ReadAllBytes(path);
            var abandoned = Path.Combine(folder.FullName, ".recent.bin.abandoned.tmp");
            var active = Path.Combine(folder.FullName, ".recent.bin.active.tmp");
            var unrelated = Path.Combine(folder.FullName, ".other.bin.abandoned.tmp");
            File.WriteAllText(abandoned, "interrupted write");
            File.WriteAllText(unrelated, "another writer");
            using (File.Open(active, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                var recorder = new CollectionRecentRecorder(path, TimeProvider.System);
                Assert.Multiple(() =>
                {
                    Assert.That(File.Exists(abandoned), Is.False);
                    Assert.That(File.Exists(active), Is.True);
                    Assert.That(File.Exists(unrelated), Is.True);
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
                });
                await recorder.FlushAsync();
            }
        }
        finally { folder.Delete(true); }
    }

    private static MonitorSample Reading(DateTimeOffset time) =>
        new(time, 40, [], 0, false, Stopwatch.GetTimestamp()) { IntervalSeconds = 2 };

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
