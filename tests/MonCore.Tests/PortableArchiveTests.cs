using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

public sealed class PortableArchiveTests
{
    private static ProcessUsage Process(string path, int pid = 42) => new(pid, 100, "worker", 10)
    { ImagePath = path, LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds };
    private static MonitorSample Sample(params ProcessUsage[] rows) =>
        new(DateTimeOffset.UnixEpoch.AddSeconds(1), 50, rows, 10_000_000) { IntervalSeconds = 1 };

    [Test]
    public void ArchiveRoundTripKeepsCaseSensitiveExecutablesAndRejectsPolicyMismatch()
    {
        var archive = new UsageArchive(TimeZoneInfo.Utc, ProcessIdentityPolicy.ExactPaths);
        archive.Add(Sample(Process("/App"), Process("/app", 43)));
        var state = archive.Export();
        Assert.Throws<InvalidDataException>(() => UsageArchive.Restore(state));
        var restored = UsageArchive.Restore(state, ProcessIdentityPolicy.ExactPaths);
        var result = restored.Query(new DateOnly(1970, 1, 1), new DateOnly(1970, 1, 1));
        Assert.That(result.Period.Apps, Has.Count.EqualTo(2));
        Assert.That(result.ObservedSeconds, Is.EqualTo(1));
        Assert.That(result.Period.Complete, Is.False);
    }

    [Test]
    [Category("Integration")]
    public async Task DiskArchivePreservesExplicitPolicyIncludingAnEmptyArchive()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var archive = new UsageArchive(identityPolicy: ProcessIdentityPolicy.ExactPaths);
            await UsageArchive.SaveAsync(file, archive.Export());
            var restored = await UsageArchive.LoadAsync(file, true, default, ProcessIdentityPolicy.ExactPaths);
            Assert.That(restored.Export().IdentityPolicyId, Is.EqualTo(ProcessIdentityPolicy.ExactPaths.Id));
            Assert.ThrowsAsync<InvalidDataException>(async () => await UsageArchive.LoadAsync(file));
        }
        finally { File.Delete(file); }
    }

    [Test]
    public void TargetedCaptureUsesExactPathsAndTrafficLifetimeDomains()
    {
        var rule = new CaptureRuleSetting(CaptureMetric.ApplicationNetwork, true, 1, 1) { Target = "/App" };
        var rules = new CaptureRules([rule], TimeSpan.Zero, 4, ProcessIdentityPolicy.ExactPaths);
        var mac = Process("/App");
        var frame = Sample(mac, Process("/app", 43));
        var reading = new ProcessNetworkReading(42, 100, 0, 0, 1_000_000, 0);
        var network = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.None, [reading]);
        Assert.That(rules.Observe(frame, network: network), Is.Empty, "Windows tokens cannot match Unix lifetimes.");
        network = network with { Processes = [reading with { LifetimeDomain = mac.LifetimeDomain, ImagePath = mac.ImagePath }] };
        Assert.That(rules.Observe(frame, network: network).Single().PeakValue, Is.EqualTo(8));
    }
    [Test]
    public void ScopedAdapterValuesStillRequireConsecutiveSamplesAndRestartAfterGaps()
    {
        var rule = new CaptureRuleSetting(CaptureMetric.ServiceMemory, true, 100, 2) { Target = "native.job" };
        var rules = new CaptureRules([rule], TimeSpan.Zero, 4, scopedValue: (_, _, _) => 200);
        MonitorSample Frame(int second, bool gap = false) => new(DateTimeOffset.UnixEpoch.AddSeconds(second), 10, [], 0, gap);
        Assert.That(rules.Observe(Frame(1)), Is.Empty);
        Assert.That(rules.Observe(Frame(2, true)), Is.Empty);
        Assert.That(rules.Observe(Frame(3)), Is.Empty);
        Assert.That(rules.Observe(Frame(4)).Single().PeakValue, Is.EqualTo(200));
    }

    [Test]
    public void AChangedBootEpochPreservesTotalsButCannotReuseAnotherBootsLifetimeCache()
    {
        var archive = new UsageArchive(TimeZoneInfo.Utc, ProcessIdentityPolicy.ExactPaths, "boot-a");
        archive.Add(Sample(Process("/App")));
        var state = archive.Export();
        var same = UsageArchive.Restore(state, ProcessIdentityPolicy.ExactPaths, "boot-a");
        var changed = UsageArchive.Restore(state, ProcessIdentityPolicy.ExactPaths, "boot-b");
        var next = Sample(Process("/App")) with { Timestamp = DateTimeOffset.UnixEpoch.AddSeconds(2) };
        same.Add(next); changed.Add(next);
        var day = new DateOnly(1970, 1, 1);
        Assert.That(same.Query(day, day).Period.Apps.Single().Lifetimes, Is.EqualTo(1));
        Assert.That(changed.Query(day, day).Period.Apps.Single().Lifetimes, Is.EqualTo(2));
        Assert.That(changed.Query(day, day).Period.Apps.Single().CpuTicks, Is.EqualTo(same.Query(day, day).Period.Apps.Single().CpuTicks));
        Assert.That(changed.Export().LifetimeEpoch, Is.EqualTo("boot-b"));
    }

    [Test]
    [Category("Integration")]
    public async Task EmptyArchiveEpochSurvivesDiskAndMalformedEpochIsRejected()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var archive = new UsageArchive(identityPolicy: ProcessIdentityPolicy.ExactPaths, lifetimeEpoch: "boot-a");
            await UsageArchive.SaveAsync(file, archive.Export());
            var loaded = await UsageArchive.LoadAsync(file, true, default, ProcessIdentityPolicy.ExactPaths, "boot-a");
            Assert.That(loaded.Export().LifetimeEpoch, Is.EqualTo("boot-a"));
            Assert.Throws<InvalidDataException>(() => UsageArchive.Restore(archive.Export() with { LifetimeEpoch = new string('x', 257) }, ProcessIdentityPolicy.ExactPaths));
        }
        finally { File.Delete(file); }
    }

}
