using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class DiskSpaceReaderTests
{
    [Test]
    public void ResetKeepsOnePendingReadAndDropsThePreviousVolumesResult()
    {
        var previous = new TaskCompletionSource<(ulong Free, ulong Total)?>();
        var current = new TaskCompletionSource<(ulong Free, ulong Total)?>();
        var reads = new List<string>();
        var reader = new WindowsResourceSampler.DiskSpaceReader(volume =>
        {
            reads.Add(volume);
            return volume == "C:" ? previous.Task : current.Task;
        });

        Assert.That(reader.Read("C:", 1), Is.Null);
        reader.Reset();
        Assert.That(reader.Read("D:", 2), Is.Null);
        reader.Reset();
        Assert.That(reader.Read("D:", 3), Is.Null);
        Assert.That(reads, Is.EqualTo(new[] { "C:" }));

        previous.SetResult((100, 200));
        Assert.That(reader.Read("D:", 4), Is.Null);
        Assert.That(reads, Is.EqualTo(new[] { "C:", "D:" }));
        current.SetResult((300, 400));
        Assert.That(reader.Read("D:", 5), Is.EqualTo((300UL, 400UL)));
        Assert.That(reads, Has.Count.EqualTo(2));
    }
}
