using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

public sealed class ResourceTrendCheckpointTests
{
    [Test]
    [Category("Integration")]
    public async Task StreamingDecodedLimitPreservesThePreviousArchiveAndRemovesTheTemporary()
    {
        var directory = Directory.CreateTempSubdirectory("WinMon.TrendLimit-");
        try
        {
            var path = Path.Combine(directory.FullName, "trends.gz");
            var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
            await ResourceTrendArchive.SaveAsync(path, new(3, start, []));
            var original = File.ReadAllBytes(path);
            var name = new string('x', 256);
            var value = new ResourceTrendValue(1, 1, 1, 1, name, ResourceTrendBreak.None)
                { DeviceId = name, DeviceLabel = name };
            var values = Enum.GetValues<ResourceTrendMetric>().ToDictionary(metric => metric, _ => value);
            var state = new ResourceTrendArchiveState(3, start.AddDays(7),
                Enumerable.Range(0, 10080).Select(index =>
                    new ResourceTrendBucket(start.AddMinutes(index), values)).ToArray());
            var error = Assert.ThrowsAsync<InvalidDataException>(() =>
                ResourceTrendArchive.SaveAsync(path, state, CompressionLevel.Fastest));
            Assert.That(error!.Message, Does.Contain("expands too large"));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
            Assert.That(directory.GetFiles("*.tmp"), Is.Empty);
        }
        finally { directory.Delete(true); }
    }

    [Test]
    [Category("Integration")]
    public async Task FastCheckpointPreservesTheExactDecodedArchiveAndLoadsThroughTheExistingReader()
    {
        var directory = Directory.CreateTempSubdirectory("WinMon.TrendCheckpoint-");
        try
        {
            var archive = new ResourceTrendArchive();
            var start = DateTimeOffset.UtcNow.AddMinutes(-10);
            for (var index = 0; index < 300; index++)
                archive.Add(new MonitorSample(start.AddSeconds(index * 2), index % 100, [], 0)
                {
                    ResourceOnly = true, IntervalSeconds = 2,
                    Resources = new() { TotalMemoryBytes = 32UL << 30, UsedMemoryBytes = 12UL << 30,
                        ReceiveBytesPerSecond = index * 17, NetworkId = "adapter", NetworkName = "Ethernet" }
                });
            var state = archive.Snapshot();
            var normal = Path.Combine(directory.FullName, "normal.gz");
            var fast = Path.Combine(directory.FullName, "fast.gz");
            await ResourceTrendArchive.SaveAsync(normal, state);
            await ResourceTrendArchive.SaveAsync(fast, state, CompressionLevel.Fastest);
            Assert.That(await Decode(fast), Is.EqualTo(await Decode(normal)));
            Assert.That(await Decode(fast), Is.EqualTo(JsonSerializer.Serialize(state)));
            var restored = (await ResourceTrendArchive.LoadAsync(fast)).Snapshot();
            Assert.That(restored.Buckets, Has.Length.EqualTo(state.Buckets.Length));
            Assert.That(restored.Buckets[^1].Values[ResourceTrendMetric.Receive],
                Is.EqualTo(state.Buckets[^1].Values[ResourceTrendMetric.Receive]));

            var original = File.ReadAllBytes(fast);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.ThrowsAsync<OperationCanceledException>(() =>
                ResourceTrendArchive.SaveAsync(fast, state, CompressionLevel.Fastest, cancelled.Token));
            Assert.That(File.ReadAllBytes(fast), Is.EqualTo(original));
            Assert.That(directory.GetFiles("*.tmp"), Is.Empty);
        }
        finally { directory.Delete(true); }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StreamingSizeLimitIncludesEveryWriteAndAllowsTheExactBoundary(bool asynchronous)
    {
        using var destination = new MemoryStream();
        using (var bounded = new BoundedStream(destination, 5, "limit"))
        {
            bounded.Write([1, 2]);
            if (asynchronous) await bounded.WriteAsync(new byte[] { 3, 4, 5 });
            else bounded.Write(new byte[] { 3, 4, 5 }, 0, 3);
            if (asynchronous)
                Assert.ThrowsAsync<InvalidDataException>(async () => await bounded.WriteAsync(new byte[] { 6 }));
            else Assert.Throws<InvalidDataException>(() => bounded.WriteByte(6));
            Assert.That(bounded.Length, Is.EqualTo(5));
            Assert.That(destination.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5 }));
        }
        Assert.That(destination.CanWrite, Is.True);
    }

    [Test]
    public void ReadLimitAllowsTheExactBoundaryAndRejectsOneByteMore()
    {
        using var exact = new BoundedStream(new MemoryStream([1, 2, 3, 4, 5]), 5, "limit");
        Assert.That(new BinaryReader(exact).ReadBytes(10), Has.Length.EqualTo(5));

        using var oversized = new BoundedStream(new MemoryStream([1, 2, 3, 4, 5, 6]), 5, "limit");
        Assert.That(() => oversized.CopyTo(Stream.Null), Throws.TypeOf<InvalidDataException>().With.Message.EqualTo("limit"));
    }

    [Test]
    public void EncodedLimitAlsoAppliesWhenGZipWritesItsFinalBlockAndTrailer()
    {
        using var destination = new MemoryStream();
        using var bounded = new BoundedStream(destination, 20, "encoded limit");
        Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await using var gzip = new GZipStream(bounded, CompressionLevel.Fastest, true);
            await gzip.WriteAsync(new byte[] { 1 });
        });
        Assert.That(destination.Length, Is.LessThanOrEqualTo(20));
        Assert.That(destination.CanWrite, Is.True);
    }

    [Test]
    public void CancelledStreamingWriteDoesNotConsumeTheLimitOrWriteToTheDestination()
    {
        using var destination = new MemoryStream();
        using var bounded = new BoundedStream(destination, 5, "limit");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await bounded.WriteAsync(new byte[] { 1 }, cancelled.Token));
        Assert.That(bounded.Length, Is.Zero);
        Assert.That(destination.Length, Is.Zero);
    }

    private static async Task<string> Decode(string path)
    {
        await using var input = File.OpenRead(path);
        await using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }
}
