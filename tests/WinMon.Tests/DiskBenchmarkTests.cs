using NUnit.Framework;
using WinMon.DiskSpeed;

namespace WinMon.Tests;

[TestFixture]
[Category("Integration")]
public sealed class DiskBenchmarkTests
{
    [Test]
    public void RunRemovesEmptyFoldersLeftByAKilledRunAndKeepsOthers()
    {
        var directory = Directory.CreateTempSubdirectory("WinMon.DiskBenchmarkTests.");
        try
        {
            var abandoned = directory.CreateSubdirectory("WinMon-DiskTest-abandoned");
            var used = directory.CreateSubdirectory("WinMon-DiskTest-used");
            File.WriteAllText(Path.Combine(used.FullName, "keep.txt"), "not ours to delete");

            DiskBenchmark.Run(directory.FullName, DiskBenchmark.BlockSize, new InlineProgress(_ => { }),
                CancellationToken.None);

            Assert.That(directory.EnumerateDirectories().Select(folder => folder.Name),
                Is.EqualTo(new[] { "WinMon-DiskTest-used" }));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    public void TwoBlockRunReportsSeparateWriteAndReadSamplesAndRemovesItsScratchFile()
    {
        var directory = Directory.CreateTempSubdirectory("WinMon.DiskBenchmarkTests.");
        try
        {
            var updates = new List<DiskTestUpdate>();
            var result = DiskBenchmark.Run(directory.FullName, 2L * DiskBenchmark.BlockSize,
                new InlineProgress(updates.Add), CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(result.WriteMegabytesPerSecond, Is.GreaterThan(0).And.LessThan(double.PositiveInfinity));
                Assert.That(result.ReadMegabytesPerSecond, Is.GreaterThan(0).And.LessThan(double.PositiveInfinity));
                Assert.That(updates.Select(update => update.Phase).Distinct(),
                    Is.EqualTo(new[] { DiskTestPhase.Write, DiskTestPhase.Read }));
                foreach (var phase in new[] { DiskTestPhase.Write, DiskTestPhase.Read })
                {
                    var phaseUpdates = updates.Where(update => update.Phase == phase).ToArray();
                    Assert.That(phaseUpdates[0].Sample, Is.Null);
                    var samples = phaseUpdates.Skip(1).Select(update => update.Sample!.Value).ToArray();
                    Assert.That(samples[0].Seconds, Is.Zero);
                    Assert.That(samples[^1].Seconds, Is.GreaterThan(0));
                    Assert.That(samples.Select(sample => sample.MegabytesPerSecond), Is.All.GreaterThan(0));
                }

                Assert.That(directory.EnumerateFileSystemInfos(), Is.Empty);
            });
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    public void CancellationAtWritePhaseStartPropagatesAndRemovesItsScratchFile()
    {
        var directory = Directory.CreateTempSubdirectory("WinMon.DiskBenchmarkTests.");
        try
        {
            using var cancellation = new CancellationTokenSource();
            var updates = new List<DiskTestUpdate>();
            var progress = new InlineProgress(update =>
            {
                updates.Add(update);
                cancellation.Cancel();
            });

            Assert.That(
                () => DiskBenchmark.Run(directory.FullName, DiskBenchmark.BlockSize, progress, cancellation.Token),
                Throws.InstanceOf<OperationCanceledException>().With
                    .Property(nameof(OperationCanceledException.CancellationToken))
                    .EqualTo(cancellation.Token));
            Assert.That(updates, Is.EqualTo(new[] { new DiskTestUpdate(DiskTestPhase.Write) }));
            Assert.That(directory.EnumerateFileSystemInfos(), Is.Empty);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private sealed class InlineProgress(Action<DiskTestUpdate> report) : IProgress<DiskTestUpdate>
    {
        public void Report(DiskTestUpdate value)
        {
            report(value);
        }
    }
}