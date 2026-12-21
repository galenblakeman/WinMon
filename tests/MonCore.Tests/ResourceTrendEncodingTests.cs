using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[Category("Integration")]
public sealed class ResourceTrendEncodingTests
{
    [Test]
    public void EncodingDoesNotKeepAnAbandonedSnapshotAlive()
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.TrendEncodingLifetime-");
        try
        {
            var weak = WriteAndAbandon(Path.Combine(folder.FullName, "trends.gz"));
            for (var attempt = 0; attempt < 3; attempt++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.That(weak.TryGetTarget(out _), Is.False);
        }
        finally { folder.Delete(true); }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task MutableOrClonedBucketsAreRevalidatedBeforeReplacingAPreviousArchive(bool cloneSnapshot)
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.TrendEncoding-");
        try
        {
            var path = Path.Combine(folder.FullName, "trends.gz");
            var original = Snapshot();
            var values = original.Buckets[0].Values.ToDictionary(pair => pair.Key, pair => pair.Value);
            var bucket = cloneSnapshot ? original.Buckets[0] : original.Buckets[0] with { Values = values };
            var state = original with { Buckets = [bucket] };
            await ResourceTrendArchive.SaveAsync(path, state);
            var saved = File.ReadAllBytes(path);
            values[ResourceTrendMetric.Cpu] = values[ResourceTrendMetric.Cpu] with { WeightedSum = double.NaN };
            if (cloneSnapshot) state = state with { Buckets = [bucket with { Values = values }] };
            Assert.ThrowsAsync<InvalidDataException>(() => ResourceTrendArchive.SaveAsync(path, state));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(saved));
            Assert.That(folder.GetFiles("*.tmp"), Is.Empty);
        }
        finally { folder.Delete(true); }
    }

    [Test]
    public async Task ProbeArraysOnAClonedSnapshotAreEncodedAgainAfterTheCallerChangesThem()
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.TrendProbeEncoding-");
        try
        {
            var path = Path.Combine(folder.FullName, "trends.gz");
            var state = Snapshot();
            await ResourceTrendArchive.SaveAsync(path, state);
            var probes = new[] { new NetworkProbeMinute("first.example", 1, 0, 0, 10, 10) };
            state = state with { Buckets = [state.Buckets[0] with { NetworkProbes = probes }] };
            await ResourceTrendArchive.SaveAsync(path, state);
            probes[0] = new("second.example", 1, 0, 0, 20, 20);
            await ResourceTrendArchive.SaveAsync(path, state);
            var restored = (await ResourceTrendArchive.LoadAsync(path)).Snapshot();
            Assert.That(restored.Buckets[0].NetworkProbes![0].Target, Is.EqualTo("second.example"));
            Assert.That(await Decode(path), Is.EqualTo(JsonSerializer.Serialize(state)));
        }
        finally { folder.Delete(true); }
    }

    [Test]
    public async Task ConcurrentCheckpointsPreserveTheExactLegacyEncodingAcrossCompressionLevels()
    {
        var folder = Directory.CreateTempSubdirectory("WinMon.TrendConcurrentEncoding-");
        try
        {
            var state = Snapshot();
            var paths = Enumerable.Range(0, 4).Select(index => Path.Combine(folder.FullName, index + ".gz")).ToArray();
            await Task.WhenAll(paths.Select((path, index) => ResourceTrendArchive.SaveAsync(path, state,
                index % 2 == 0 ? CompressionLevel.Fastest : CompressionLevel.SmallestSize)));
            foreach (var path in paths)
                Assert.That(await Decode(path), Is.EqualTo(JsonSerializer.Serialize(state)));
        }
        finally { folder.Delete(true); }
    }

    private static ResourceTrendArchiveState Snapshot()
    {
        var archive = new ResourceTrendArchive();
        archive.Add(new MonitorSample(new DateTimeOffset(2026, 12, 12, 0, 0, 2, TimeSpan.Zero), 30, [], 0)
        {
            IntervalSeconds = 2,
            Resources = new() { NetworkId = "adapter", NetworkName = "Ethernet \u03bb", ReceiveBytesPerSecond = 100 }
        });
        return archive.Snapshot();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<ResourceTrendBucket> WriteAndAbandon(string path)
    {
        var state = Snapshot();
        ResourceTrendArchive.SaveAsync(path, state).GetAwaiter().GetResult();
        return new(state.Buckets[0]);
    }

    private static async Task<string> Decode(string path)
    {
        await using var stream = File.OpenRead(path);
        await using var compressed = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(compressed);
        return await reader.ReadToEndAsync();
    }
}
