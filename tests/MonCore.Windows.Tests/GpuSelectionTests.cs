using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class GpuSelectionTests
{
    private const string Discrete = "0x00000000_0x000150b2";
    private const string Integrated = "0x00000000_0x00016000";
    private const string Software = "0x00000000_0x000165bb";
    private static readonly MonitorSample Empty = new(DateTimeOffset.UnixEpoch, null, [], 0, false, 1);
    private WindowsGpuSampler.EngineCounter[] _counters = [];
    private uint _status;
    private int _classifications;

    [SetUp]
    public void SetUp()
    {
        _status = 0;
        _classifications = 0;
        _counters = [Engine(Discrete, 7.8), Engine(Integrated, 0), Engine(Software, 0)];
    }

    [TestCase("invalid", false)]
    [TestCase("invalid", true)]
    [TestCase("absent", false)]
    [TestCase("failed", false)]
    public void MissedReadingKeepsTheSelectedHardwareGpu(string kind, bool trendsOnly)
    {
        using var sampler = Create([Software + "/0"]);
        Sample(sampler, trendsOnly);
        Assert.That(Sample(sampler, trendsOnly).GpuPercent, Is.EqualTo(7.8));
        var normal = _counters;

        if (kind == "failed") _status = 5;
        else _counters = kind == "invalid" ? [Engine(Discrete, 0, 9), .. normal[1..]] : normal[1..];
        var missed = Sample(sampler, trendsOnly);
        _status = 0;
        _counters = normal;
        var next = Sample(sampler, trendsOnly);
        var restored = Sample(sampler, trendsOnly);

        Assert.Multiple(() =>
        {
            Assert.That(missed.GpuId, Is.EqualTo(Discrete + "/0"));
            Assert.That(missed.GpuPercent, Is.Null, "A missed reading is unknown, not zero or another GPU's load.");
            Assert.That(next.GpuId, Is.EqualTo(Discrete + "/0"));
            Assert.That(restored.GpuId, Is.EqualTo(Discrete + "/0"));
            Assert.That(restored.GpuPercent, Is.EqualTo(7.8));
        });
    }

    [Test]
    public void RemovedGpuYieldsToOtherHardwareButNeverToSoftware()
    {
        using var sampler = Create([Software + "/0"]);
        Sample(sampler);
        Sample(sampler);

        _counters = [Engine(Integrated, 1), Engine(Software, 90)];
        Assert.That(Sample(sampler).GpuPercent, Is.Null);
        Assert.That(Sample(sampler).GpuPercent, Is.Null);
        Assert.That(Sample(sampler).GpuId, Is.EqualTo(Integrated + "/0"));

        _counters = [Engine(Software, 90)];
        string[] ids = [.. Enumerable.Range(0, 5).Select(_ => Sample(sampler).GpuId)];
        Assert.That(ids, Has.None.EqualTo(Software + "/0"));
        Assert.That(ids[^1], Is.Empty);
        Assert.That(_classifications, Is.EqualTo(1), "Known adapters are not enumerated again.");
    }

    [Test]
    public void BusierHardwareGpuIsStillFollowedImmediately()
    {
        using var sampler = Create([Software + "/0"]);
        Sample(sampler);
        Sample(sampler);
        _counters = [Engine(Discrete, 5), Engine(Integrated, 40), Engine(Software, 90)];
        Assert.That(Sample(sampler).GpuId, Is.EqualTo(Integrated + "/0"));
    }

    [Test]
    public void SoftwareAdapterRemainsAvailableWithoutHardware()
    {
        _counters = [Engine(Software, 12)];
        using var sampler = Create([]);
        Sample(sampler);
        Assert.That(Sample(sampler).GpuId, Is.EqualTo(Software + "/0"));
    }

    private WindowsGpuSampler Create(HashSet<string> excluded)
    {
        return new WindowsGpuSampler(collectEngineData: () => _status, readStressCounters: () => _counters,
            discoverDevices: () => [], findExcludedAdapters: () =>
            {
                _classifications++;
                return excluded;
            });
    }

    private static ResourceSample Sample(WindowsGpuSampler sampler, bool trendsOnly = false)
    {
        return sampler.Sample(Empty, false, trendsOnly: trendsOnly).Resources;
    }

    private static WindowsGpuSampler.EngineCounter Engine(string luid, double value, uint status = 0)
    {
        return new WindowsGpuSampler.EngineCounter($"pid_7_luid_{luid}_phys_0_eng_0_engtype_3D", value, status);
    }
}
