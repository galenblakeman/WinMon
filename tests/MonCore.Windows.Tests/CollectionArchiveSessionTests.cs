using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.CollectionService;

namespace MonCore.Windows.Tests;

[NUnit.Framework.Category("Integration")]
public sealed class CollectionArchiveSessionTests
{
    [Test]
    public async Task SessionReplacesStaleHealthHoldsTheWriterLockAndPersistsTheFinalReading()
    {
        using var fixture = new ArchiveFolder();
        File.WriteAllText(fixture.Paths.Health, "stale health");
        var start = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
        var reads = 0;
        var waits = 0;
        var disposed = false;
        var stamp = System.Diagnostics.Stopwatch.GetTimestamp();
        await CollectionArchiveSession.RunAsync(fixture.Paths, () =>
        {
            Assert.That(File.Exists(fixture.Paths.Health), Is.False);
            return new Samples(() =>
            {
                Assert.That(() => File.Open(fixture.Paths.WriterLock, FileMode.Open, FileAccess.ReadWrite,
                    FileShare.None).Dispose(), Throws.TypeOf<IOException>());
                return new MonitorSample(start.AddSeconds(++reads * 2), 40, [], 0, false,
                    stamp + reads * 2 * System.Diagnostics.Stopwatch.Frequency) { IntervalSeconds = 2 };
            }, () => disposed = true);
        }, TimeProvider.System, CancellationToken.None, _ => ValueTask.FromResult(++waits <= 2));

        var archive = await ResourceTrendArchive.LoadAsync(fixture.Paths.Archive);
        using var recentFile = File.OpenRead(fixture.Paths.RecentHistory);
        var recent = RestartHistory.ReadNormalArchive(recentFile, RestartClock.System);
        using var unlocked = File.Open(fixture.Paths.WriterLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Multiple(() =>
        {
            Assert.That(disposed, Is.True);
            Assert.That(recent!.Samples, Has.Count.EqualTo(2));
            Assert.That(recent.Samples.All(sample => sample.ResourceOnly && sample.Processes.Count == 0), Is.True);
            Assert.That(recent.Samples[^1].Timestamp, Is.EqualTo(start.AddSeconds(4)));
            Assert.That(archive.Snapshot().EndUtc, Is.EqualTo(start.AddSeconds(4)));
            Assert.That(archive.Snapshot().Buckets.Sum(bucket => bucket.Values[ResourceTrendMetric.Cpu].ObservedSeconds),
                Is.EqualTo(4));
            Assert.That(File.ReadAllText(fixture.Paths.Health), Does.EndWith("|False").And.Not.EqualTo("stale health"));
        });
    }

    [Test]
    public void ContendedLockLeavesPreviouslyWrittenHealthAlone()
    {
        using var fixture = new ArchiveFolder();
        File.WriteAllText(fixture.Paths.Health, "current owner");
        using var existing = File.Open(fixture.Paths.WriterLock, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Assert.That(async () => await CollectionArchiveSession.RunAsync(fixture.Paths,
            () => throw new AssertionException("A competing collector must not open sampling."),
            TimeProvider.System, CancellationToken.None), Throws.TypeOf<IOException>());
        Assert.That(File.ReadAllText(fixture.Paths.Health), Is.EqualTo("current owner"));
    }

    private sealed class Samples(Func<MonitorSample?> read, Action dispose) : ICollectionSampleSource
    {
        public MonitorSample? Read() => read();
        public void Dispose() => dispose();
    }

    [Test]
    public async Task DamagedArchiveIsSetAsideAndCollectionStartsEmpty()
    {
        using var fixture = new ArchiveFolder();
        await File.WriteAllBytesAsync(fixture.Paths.Archive, new byte[64]);

        var archive = await CollectionArchiveSession.LoadArchiveAsync(fixture.Paths.Archive, CancellationToken.None);

        var directory = Path.GetDirectoryName(fixture.Paths.Archive)!;
        Assert.Multiple(() =>
        {
            Assert.That(archive.Snapshot().Buckets, Is.Empty);
            Assert.That(File.Exists(fixture.Paths.Archive), Is.False);
            Assert.That(Directory.GetFiles(directory, "trends.gz.invalid-*"), Has.Length.EqualTo(1));
        });
    }

    private sealed class ArchiveFolder : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("WinMon.CollectionArchive-");
        internal CollectionArchiveSession.Paths Paths => new(Path.Combine(_directory.FullName, "writer.lock"),
            Path.Combine(_directory.FullName, "health.txt"), Path.Combine(_directory.FullName, "trends.gz"));

        public void Dispose()
        {
            foreach (var file in _directory.EnumerateFiles()) file.Delete();
            _directory.Delete();
        }
    }
}
