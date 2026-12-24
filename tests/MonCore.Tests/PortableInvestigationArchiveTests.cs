using System.Diagnostics;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

public sealed class PortableInvestigationArchiveTests
{
    private sealed record LegacyArchive(int Version, string CorrelationId, InvestigationHistory.Frame[] Frames);
    [Test]
    [Category("Integration")]
    public void CorrelatedArchiveRestoresUsageAtRebasedKeysWithoutRebasingNativeTrafficClocks()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gz");
        MonitorSession Session() => new(() => throw new NotSupportedException(), () => new(), action => action(),
            identityPolicy: ProcessIdentityPolicy.ExactPaths, retainUsageHistory: true, retainConnectionProcessSamples: false);
        var session = Session();
        var process = new ProcessUsage(42, 100, "app", 10) { LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds, ImagePath = "/App" };
        var samples = Enumerable.Range(1, 2).Select(second => new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(second), 50,
            [process], 0, MonotonicTimestamp: second * Stopwatch.Frequency) { IntervalSeconds = 1, IntervalCpuTicks = 10_000_000 }).ToArray();
        var network = new ProcessNetworkFrame(123, Stopwatch.Frequency, ProcessNetworkQuality.Incomplete,
            [new(42, 100, 10, 20, 1, 2) { LifetimeDomain = process.LifetimeDomain, ImagePath = process.ImagePath }])
            { ObservationSessionId = Guid.NewGuid(), Owners = [process] };
        foreach (var sample in samples) session.Record(sample, sample, network: network);
        try
        {
            session.CaptureInvestigation().SaveArchive(file, "resource-sha");
            Assert.That(InvestigationHistory.LoadArchive(file, "other-sha"), Is.Null);
            var archive = InvestigationHistory.LoadArchive(file, "resource-sha")!;
            var shifted = samples.Select(sample => sample with { MonotonicTimestamp = sample.MonotonicTimestamp + 10 * Stopwatch.Frequency }).ToArray();
            var mapping = samples.Select((sample, index) => (Old: SampleKey.Of(sample), New: SampleKey.Of(shifted[index]))).ToDictionary(pair => pair.Old, pair => pair.New);
            var restored = Session(); foreach (var sample in shifted) restored.Record(sample);
            restored.RestoreInvestigation(archive.Rebase(shifted, mapping));
            Assert.That(restored.UsageHistory.Query(shifted[^1], 2)!.Apps.Single().CpuTicks,
                Is.EqualTo(session.UsageHistory.Query(samples[^1], 2)!.Apps.Single().CpuTicks));
            Assert.That(restored.Connections.Find(shifted[^1])!.Network!.TimestampQpc, Is.EqualTo(123));
            Assert.That(restored.Connections.Find(shifted[^1])!.Network!.Processes.Single().LifetimeDomain, Is.EqualTo(process.LifetimeDomain));
        }
        finally { File.Delete(file); }
    }
    [Test]
    public void AmbiguousWallTimesRequireTheExactResourceKeyMapping()
    {
        MonitorSession Session() => new(() => throw new NotSupportedException(), () => new(), action => action(),
            identityPolicy: ProcessIdentityPolicy.ExactPaths, retainUsageHistory: true);
        var first = new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(1), 50,
            [new ProcessUsage(42, 100, "old", 10) { LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds, ImagePath = "/old" }],
            0, MonotonicTimestamp: Stopwatch.Frequency) { IntervalSeconds = 1, IntervalCpuTicks = 10_000_000 };
        var second = first with { MonotonicTimestamp = 2 * Stopwatch.Frequency,
            Processes = [first.Processes[0] with { Name = "new", ImagePath = "/new" }] };
        var source = Session(); source.Record(first, first); source.Record(second, second);
        var target = second with { MonotonicTimestamp = 20 * Stopwatch.Frequency };
        var archive = source.CaptureInvestigation();
        var ambiguous = Session(); ambiguous.Record(target); ambiguous.RestoreInvestigation(archive.Rebase([target]));
        Assert.That(ambiguous.UsageHistory.Query(target, 1), Is.Null);
        var exact = Session(); exact.Record(target);
        exact.RestoreInvestigation(archive.Rebase([target], new Dictionary<SampleKey, SampleKey> { [SampleKey.Of(second)] = SampleKey.Of(target) }));
        Assert.That(exact.UsageHistory.Query(target, 1)!.Apps.Single().ImagePath, Is.EqualTo("/new"));
    }

    [Test]
    [Category("Integration")]
    public void InvalidArchiveDoesNotReplaceAnExistingDestination()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gz");
        File.WriteAllText(file, "preserve");
        var session = new MonitorSession(() => throw new NotSupportedException(), () => new(), action => action(), retainUsageHistory: true);
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 50, [new(42, 100, "bad", double.NaN)], 0)
            { IntervalSeconds = 1, IntervalCpuTicks = 10_000_000 };
        session.Record(sample, sample);
        try
        {
            Assert.Throws<InvalidDataException>(() => session.CaptureInvestigation().SaveArchive(file, "resource-sha"));
            Assert.That(File.ReadAllText(file), Is.EqualTo("preserve"));
        }
        finally { File.Delete(file); }
    }

    [Test]
    [Category("Integration")]
    public void DenseDefaultWindowFitsTheDecodedBudgetWithoutRepeatingOwnerMetadata()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gz");
        var processes = Enumerable.Range(1, 400).Select(pid => new ProcessUsage(pid, 100 + pid, "worker" + pid, 0)
        { LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds, ImagePath = "/Applications/" + new string('a', 512) + "/worker" + pid }).ToArray();
        var observations = processes.Select(p => new UsageHistory.Observation(new UsageHistory.Owner(p.Identity,
            p.ImagePath, p.Name, p.ImagePath, "app", "publisher", true), 1, 2, null)).ToArray();
        var owners = processes.Take(60).ToArray();
        var network = new ProcessNetworkFrame(123, Stopwatch.Frequency, ProcessNetworkQuality.Incomplete,
            owners.Select(p => new ProcessNetworkReading(p.ProcessId, p.CreationTicks, 1, 2, 1, 2)
            { LifetimeDomain = p.LifetimeDomain, ImagePath = p.ImagePath }).ToArray())
            { ObservationSessionId = Guid.NewGuid(), Owners = owners };
        var frames = Enumerable.Range(0, 1800).Select(i =>
        {
            var key = new SampleKey((i + 1L) * Stopwatch.Frequency, DateTimeOffset.UnixEpoch.AddSeconds(i + 1));
            // The Usage reference budget retains only the last 500,000 observations.
            return new InvestigationHistory.Frame(key, null, false, null, owners, network,
                i < 550 ? null : new UsageHistory.Frame(key, 1, true, 1000, 400, observations));
        }).ToArray();
        try
        {
            new InvestigationHistory(frames).SaveArchive(file, "resource-sha");
            long decodedBytes = 0;
            using (var stream = new System.IO.Compression.GZipStream(File.OpenRead(file), System.IO.Compression.CompressionMode.Decompress))
            {
                var buffer = new byte[65536]; int read;
                while ((read = stream.Read(buffer)) > 0) decodedBytes += read;
            }
            Assert.That(decodedBytes, Is.LessThan(200L * 1024 * 1024));
            var loaded = InvestigationHistory.LoadArchive(file, "resource-sha")!;
            var first = loaded.Find(new MonitorSample(frames[550].Key.Timestamp, 0, [], 0, MonotonicTimestamp: frames[550].Key.MonotonicTimestamp))!;
            var last = loaded.Find(new MonitorSample(frames[^1].Key.Timestamp, 0, [], 0, MonotonicTimestamp: frames[^1].Key.MonotonicTimestamp))!;
            Assert.That(last.Usage!.Observations, Has.Length.EqualTo(400));
            Assert.That(last.Usage.Observations[0].Owner.ImagePath, Is.EqualTo(processes[0].ImagePath));
            Assert.That(last.Network!.TimestampQpc, Is.EqualTo(123));
            Assert.That(last.Usage.Observations[0].Owner, Is.SameAs(first.Usage!.Observations[0].Owner));
        }
        finally { File.Delete(file); }
    }

    [Test]
    [Category("Integration")]
    public void LegacyArchiveStillLoadsAndCompactReferencesRejectOutOfRangeIndices()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gz");
        var key = new SampleKey(Stopwatch.Frequency, DateTimeOffset.UnixEpoch.AddSeconds(1));
        var process = new ProcessUsage(42, 100, "app", 0) { LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds, ImagePath = "/App" };
        var owner = new UsageHistory.Owner(process.Identity, "/App", "app", "/App", "", "", true);
        var frame = new InvestigationHistory.Frame(key, null, false, null, [process], null,
            new UsageHistory.Frame(key, 1, true, 10, 1, [new(owner, 1, 2, null)]));
        var sample = new MonitorSample(key.Timestamp, 0, [], 0, MonotonicTimestamp: key.MonotonicTimestamp);
        try
        {
            using (var compressed = new System.IO.Compression.GZipStream(File.Create(file), System.IO.Compression.CompressionLevel.Fastest))
                System.Text.Json.JsonSerializer.Serialize(compressed, new LegacyArchive(1, "sha", [frame]), InvestigationHistory.Json);
            Assert.That(InvestigationHistory.LoadArchive(file, "sha")!.Find(sample)!.Usage!.Observations.Single().Owner.ImagePath, Is.EqualTo("/App"));
            new InvestigationHistory([frame]).SaveArchive(file, "sha");
            System.Text.Json.Nodes.JsonNode json;
            using (var compressed = new System.IO.Compression.GZipStream(File.OpenRead(file), System.IO.Compression.CompressionMode.Decompress))
                json = System.Text.Json.Nodes.JsonNode.Parse(compressed)!;
            Assert.That(json["Version"]!.GetValue<int>(), Is.EqualTo(2));
            json["EncodedFrames"]![0]!["Usage"]!["Observations"]![0]!["Owner"] = -1;
            using (var compressed = new System.IO.Compression.GZipStream(File.Create(file), System.IO.Compression.CompressionLevel.Fastest))
                System.Text.Json.JsonSerializer.Serialize(compressed, json, InvestigationHistory.Json);
            Assert.Throws<InvalidDataException>(() => InvestigationHistory.LoadArchive(file, "sha"));
            Assert.That(InvestigationHistory.LoadArchive(file, "other-sha"), Is.Null);
            json["EncodedFrames"]![0]!["Usage"]!["Observations"]![0]!.AsObject().Remove("Owner");
            using (var compressed = new System.IO.Compression.GZipStream(File.Create(file), System.IO.Compression.CompressionLevel.Fastest))
                System.Text.Json.JsonSerializer.Serialize(compressed, json, InvestigationHistory.Json);
            Assert.That(() => InvestigationHistory.LoadArchive(file, "sha"),
                Throws.InstanceOf<InvalidDataException>().With.InnerException.InstanceOf<System.Text.Json.JsonException>());
        }
        finally { File.Delete(file); }
    }

    [TestCase("ProcessOwners", "metadata table")]
    [TestCase("UsageOwners/0/Name", "metadata table")]
    [TestCase("UsageOwners/0/Key", "metadata table")]
    [TestCase("UsageOwners/0/ImagePath", "metadata table")]
    [TestCase("UsageOwners/0/AppName", "metadata table")]
    [TestCase("UsageOwners/0/Publisher", "metadata table")]
    [TestCase("UsageOwners/0", "metadata table")]
    [TestCase("EncodedFrames/0", "encoded investigation frame")]
    [TestCase("EncodedFrames/0/Frame", "encoded investigation frame")]
    [TestCase("EncodedFrames/0/NetworkOwners", "encoded investigation frame")]
    [TestCase("EncodedFrames/0/Frame/Network", "encoded investigation frame")]
    [TestCase("EncodedFrames/0/Usage/Observations", "encoded investigation frame")]
    [TestCase("EncodedFrames/0/Owners/0=9", "owner index")]
    [TestCase("EncodedFrames/0/NetworkOwners/0=-1", "owner index")]
    [Category("Integration")]
    public void DamagedArchiveSectionsAreRejected(string damage, string reason)
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gz");
        var key = new SampleKey(Stopwatch.Frequency, DateTimeOffset.UnixEpoch.AddSeconds(1));
        var process = new ProcessUsage(42, 100, "app", 0) { LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds, ImagePath = "/App" };
        var network = new ProcessNetworkFrame(123, Stopwatch.Frequency, ProcessNetworkQuality.Incomplete,
            [new(42, 100, 10, 20, 1, 2) { LifetimeDomain = process.LifetimeDomain, ImagePath = process.ImagePath }])
            { ObservationSessionId = Guid.NewGuid(), Owners = [process] };
        var frame = new InvestigationHistory.Frame(key, null, false, null, [process], network, new UsageHistory.Frame(key, 1, true, 10, 1,
            [new(new UsageHistory.Owner(process.Identity, "/App", "app", "/App", "", "", true), 1, 2, null)]));
        try
        {
            new InvestigationHistory([frame]).SaveArchive(file, "sha");
            Assert.That(InvestigationHistory.LoadArchive(file, "sha"), Is.Not.Null);
            System.Text.Json.Nodes.JsonNode json;
            using (var compressed = new System.IO.Compression.GZipStream(File.OpenRead(file), System.IO.Compression.CompressionMode.Decompress))
                json = System.Text.Json.Nodes.JsonNode.Parse(compressed)!;
            var parts = damage.Split('=');
            var path = parts[0].Split('/');
            var parent = path[..^1].Aggregate(json, (node, name) => int.TryParse(name, out var at) ? node[at]! : node[name]!);
            System.Text.Json.Nodes.JsonNode? value = parts.Length > 1 ? int.Parse(parts[1]) : null;
            if (parent is System.Text.Json.Nodes.JsonArray array) array[int.Parse(path[^1])] = value;
            else
            {
                Assert.That(parent[path[^1]], Is.Not.Null, "The fixture must damage a value that is present.");
                parent[path[^1]] = value;
            }
            using (var compressed = new System.IO.Compression.GZipStream(File.Create(file), System.IO.Compression.CompressionLevel.Fastest))
                System.Text.Json.JsonSerializer.Serialize(compressed, json, InvestigationHistory.Json);

            Assert.That(() => InvestigationHistory.LoadArchive(file, "sha"),
                Throws.InstanceOf<InvalidDataException>().With.Message.Contains(reason));
        }
        finally { File.Delete(file); }
    }

    [Test]
    [Category("Integration")]
    public void MetadataTablesPreserveDistinctExactPathsForOneLifetime()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gz");
        var frames = new[] { "/App", "/app" }.Select((path, index) =>
        {
            var key = new SampleKey((index + 1L) * Stopwatch.Frequency, DateTimeOffset.UnixEpoch.AddSeconds(index + 1));
            var process = new ProcessUsage(42, 100, "app", 0) { LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds, ImagePath = path };
            var owner = new UsageHistory.Owner(process.Identity, path, "app", path, "", "", true);
            return new InvestigationHistory.Frame(key, null, false, null, [process], null,
                new UsageHistory.Frame(key, 1, true, 10, 1, [new(owner, 1, 2, null)]));
        }).ToArray();
        try
        {
            new InvestigationHistory(frames).SaveArchive(file, "sha");
            var loaded = InvestigationHistory.LoadArchive(file, "sha")!;
            var restored = frames.Select(f => loaded.Find(new MonitorSample(f.Key.Timestamp, 0, [], 0, MonotonicTimestamp: f.Key.MonotonicTimestamp))!).ToArray();
            Assert.That(restored.Select(f => f.Owners!.Single().ImagePath), Is.EqualTo(new[] { "/App", "/app" }));
            Assert.That(restored.Select(f => f.Usage!.Observations.Single().Owner.ImagePath), Is.EqualTo(new[] { "/App", "/app" }));
        }
        finally { File.Delete(file); }
    }

}
