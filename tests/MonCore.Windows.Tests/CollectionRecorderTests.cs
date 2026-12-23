using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.CollectionService;

namespace MonCore.Windows.Tests;

public sealed class CollectionRecorderTests
{
    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        internal static readonly DateTimeOffset Start = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public override DateTimeOffset GetUtcNow() => Start.AddTicks(_ticks);
        internal void Advance(int seconds) => _ticks += TimeSpan.FromSeconds(seconds).Ticks;
    }

    private sealed class Fixture
    {
        internal readonly Clock Clock = new();
        internal readonly ResourceTrendArchive Archive = new();
        internal readonly List<ResourceTrendArchiveState> Saves = [];
        internal readonly List<(DateTimeOffset Reading, bool Failed)> Health = [];
        internal readonly CollectionRecorder Recorder;
        internal Func<Task> Write = () => Task.CompletedTask;

        internal Fixture()
        {
            Recorder = new(Archive, Clock, snapshot =>
            {
                Saves.Add(snapshot);
                return Write();
            }, (reading, failed) => Health.Add((reading, failed)));
        }

        internal MonitorSample Sample(int advance = 2, double? cpu = 40, bool gap = false)
        {
            Clock.Advance(advance);
            return new MonitorSample(Clock.GetUtcNow(), cpu, [], 0, gap)
            {
                IntervalSeconds = gap ? 0 : Math.Min(advance, 2)
            };
        }
    }

    [Test]
    public void SecondaryDriveAloneKeepsMinuteCoverageAndPreservesZero()
    {
        var f = new Fixture();
        f.Recorder.Record(f.Sample(cpu: null) with
        {
            Resources = new ResourceSample
            {
                SecondaryDiskName = "D:", SecondaryDiskActivePercent = 0,
                SecondaryDiskReadBytesPerSecond = 128, SecondaryDiskWriteBytesPerSecond = 256
            }
        });
        var values = f.Saves.Single().Buckets.Single().Values;
        Assert.That(values[ResourceTrendMetric.SecondaryDiskActive].Average, Is.Zero);
        Assert.That(values[ResourceTrendMetric.SecondaryDiskActive].DeviceLabel, Is.EqualTo("D:"));
        Assert.That(values[ResourceTrendMetric.SecondaryDiskRead].Average, Is.EqualTo(128));
        Assert.That(values[ResourceTrendMetric.SecondaryDiskWrite].Average, Is.EqualTo(256));
    }

    [Test]
    public void WarmupDoesNotDelayTheFirstValidHealthReadingByEightSeconds()
    {
        var f = new Fixture();
        f.Recorder.Record(f.Sample() with { IntervalSeconds = 0 });
        Assert.That(f.Health, Is.Empty);
        var first = f.Sample();
        f.Recorder.Record(first);
        Assert.That(f.Health, Is.EqualTo(new[] { (first.Timestamp, false) }));
        f.Recorder.Record(f.Sample());
        Assert.That(f.Health, Has.Count.EqualTo(1));
        f.Recorder.Record(f.Sample(6));
        Assert.That(f.Health, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task CheckpointAndHealthUseSeparateCadencesAndFlushOnlyUnsavedSamples()
    {
        var f = new Fixture();
        f.Recorder.Record(f.Sample());
        f.Recorder.Record(f.Sample(7));
        Assert.That(f.Health, Has.Count.EqualTo(1));
        f.Recorder.Record(f.Sample(1));
        f.Recorder.Record(f.Sample(51));
        Assert.That(f.Saves, Has.Count.EqualTo(1));
        f.Recorder.Record(f.Sample(1));
        Assert.That(f.Saves, Has.Count.EqualTo(2));
        await f.Recorder.FlushAsync();
        Assert.That(f.Saves, Has.Count.EqualTo(2));
        f.Recorder.Record(f.Sample());
        await f.Recorder.FlushAsync();
        Assert.Multiple(() =>
        {
            Assert.That(f.Health.Select(row => row.Reading), Is.EqualTo(new[]
            {
                Clock.Start.AddSeconds(2), Clock.Start.AddSeconds(10), Clock.Start.AddSeconds(61)
            }));
            Assert.That(f.Saves.Select(state => state.EndUtc), Is.EqualTo(new[]
            {
                Clock.Start.AddSeconds(2), Clock.Start.AddSeconds(62), Clock.Start.AddSeconds(64)
            }));
        });
    }

    [Test]
    public async Task SuspendedAndGapTicksDoNotInflateObservedCoverage()
    {
        var f = new Fixture();
        var readings = new Queue<MonitorSample?>();
        readings.Enqueue(f.Sample());
        readings.Enqueue(null);
        readings.Enqueue(f.Sample(70, gap: true));
        readings.Enqueue(f.Sample(cpu: null));
        var resumed = f.Sample();
        readings.Enqueue(resumed);
        using var cancel = new CancellationTokenSource();

        await f.Recorder.RunAsync(_ =>
        {
            if (readings.Count != 0) return ValueTask.FromResult(true);
            cancel.Cancel();
            return ValueTask.FromCanceled<bool>(cancel.Token);
        }, readings.Dequeue, cancel.Token);
        await f.Recorder.FlushAsync();

        var buckets = f.Saves[^1].Buckets;
        Assert.Multiple(() =>
        {
            Assert.That(f.Saves[^1].EndUtc, Is.EqualTo(resumed.Timestamp));
            Assert.That(buckets, Has.Length.EqualTo(2));
            Assert.That(buckets.Sum(b => b.Values[ResourceTrendMetric.Cpu].ObservedSeconds), Is.EqualTo(4));
            Assert.That(buckets[^1].Values[ResourceTrendMetric.Cpu].Break,
                Is.EqualTo(ResourceTrendBreak.CollectionRestart));
        });
    }

    [Test]
    public async Task FlushWaitsForPendingCheckpointAndRetriesWithLatestReadingsAfterFailure()
    {
        var f = new Fixture();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Write = () => pending.Task;
        f.Recorder.Record(f.Sample());
        var latest = f.Sample(65);
        f.Recorder.Record(latest);
        Assert.Multiple(() =>
        {
            Assert.That(f.Saves, Has.Count.EqualTo(1));
            Assert.That(f.Health, Has.Count.EqualTo(2));
        });

        f.Write = () => Task.CompletedTask;
        var flush = f.Recorder.FlushAsync();
        Assert.That(flush.IsCompleted, Is.False);
        pending.SetException(new IOException("Simulated checkpoint failure."));
        await flush;

        Assert.That(f.Saves.Select(s => s.EndUtc),
            Is.EqualTo(new[] { Clock.Start.AddSeconds(2), latest.Timestamp }));
    }

    [Test]
    public async Task PendingCheckpointDoesNotBlockHealthOrStartAnotherWrite()
    {
        var f = new Fixture();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Write = () => pending.Task;
        f.Recorder.Record(f.Sample());
        var latest = f.Sample(40);
        f.Recorder.Record(latest);
        Assert.Multiple(() =>
        {
            Assert.That(f.Saves, Has.Count.EqualTo(1));
            Assert.That(f.Health[^1], Is.EqualTo((latest.Timestamp, false)));
        });
        pending.SetException(new IOException("Slow checkpoint failed."));
        f.Write = () => Task.CompletedTask;
        f.Recorder.Record(f.Sample(8));
        Assert.That(f.Health[^1].Failed, Is.True);
        await f.Recorder.FlushAsync();
        Assert.That(f.Saves[^1].EndUtc, Is.EqualTo(Clock.Start.AddSeconds(50)));
    }

    [Test]
    public void FailedCheckpointMarksHealthAndRetriesEvenWithoutNewReadings()
    {
        var f = new Fixture { Write = () => Task.FromException(new UnauthorizedAccessException()) };
        var valid = f.Sample();
        f.Recorder.Record(valid);
        f.Recorder.Record(f.Sample(8, cpu: null));
        f.Write = () => Task.CompletedTask;
        f.Recorder.Record(f.Sample(52, cpu: null));
        f.Recorder.Record(f.Sample(8, cpu: null));
        Assert.Multiple(() =>
        {
            Assert.That(f.Saves, Has.Count.EqualTo(2));
            Assert.That(f.Health, Is.EqualTo(new[]
            {
                (valid.Timestamp, false), (valid.Timestamp, true), (valid.Timestamp, true),
                (valid.Timestamp, false)
            }));
        });
    }

    [Test]
    public void UnexpectedCheckpointErrorsStillReachTheService()
    {
        var f = new Fixture { Write = () => Task.FromException(new InvalidOperationException("fatal")) };
        f.Recorder.Record(f.Sample());
        Assert.That(() => f.Recorder.Record(f.Sample()), Throws.InvalidOperationException.With.Message.EqualTo("fatal"));
        Assert.That(async () => await f.Recorder.FlushAsync(), Throws.InvalidOperationException.With.Message.EqualTo("fatal"));
        Assert.That(f.Saves, Has.Count.EqualTo(1));
    }
}
