using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;

namespace WinMon.Tests;

[TestFixture]
public sealed class SavedIncidentResourceTests
{
    private static readonly CaptureMetric[] Probes = [CaptureMetric.NetworkProbeLatency, CaptureMetric.NetworkProbeTimeout];

    private static IEnumerable<TestCaseData> Resources()
    {
        yield return Case("", Enum.GetValues<CaptureMetric>());
        yield return Case("cpu", CaptureMetric.Cpu, CaptureMetric.Process, CaptureMetric.ApplicationCpu, CaptureMetric.ServiceCpu);
        yield return Case("cpu temperature", CaptureMetric.CpuTemperature);
        yield return Case("gpu", CaptureMetric.Gpu);
        yield return Case("gpu temperature", CaptureMetric.GpuTemperature);
        yield return Case("memory", CaptureMetric.Memory, CaptureMetric.ApplicationMemory, CaptureMetric.ServiceMemory,
            CaptureMetric.CommitUtilizationPercent, CaptureMetric.PagingReadsPerSecond);
        yield return Case("memory commit", CaptureMetric.CommitUtilizationPercent);
        yield return Case("paging", CaptureMetric.PagingReadsPerSecond);
        yield return Case("paging reads", CaptureMetric.PagingReadsPerSecond);
        yield return Case("network", [CaptureMetric.Network, CaptureMetric.ApplicationNetwork, CaptureMetric.ServiceNetwork, .. Probes]);
        yield return Case("disk", CaptureMetric.PrimaryDisk, CaptureMetric.SecondaryDisk, CaptureMetric.PrimaryDiskLatency,
            CaptureMetric.SecondaryDiskLatency);
        yield return Case("disk latency", CaptureMetric.PrimaryDiskLatency, CaptureMetric.SecondaryDiskLatency);
        yield return Case("disk activity", CaptureMetric.PrimaryDisk, CaptureMetric.SecondaryDisk);
        yield return Case("primary disk", CaptureMetric.PrimaryDisk, CaptureMetric.PrimaryDiskLatency);
        yield return Case("secondary disk", CaptureMetric.SecondaryDisk, CaptureMetric.SecondaryDiskLatency);
        yield return Case("primary disk latency", CaptureMetric.PrimaryDiskLatency);
        yield return Case("secondary disk latency", CaptureMetric.SecondaryDiskLatency);
        yield return Case("primary disk activity", CaptureMetric.PrimaryDisk);
        yield return Case("secondary disk activity", CaptureMetric.SecondaryDisk);
        yield return Case("unknown");
    }

    [TestCaseSource(nameof(Resources))]
    public void ResourceNamesSelectOnlyTheirOwnMetrics(string resource, CaptureMetric[] expected)
    {
        Assert.That(Enum.GetValues<CaptureMetric>().Where(metric => AiSavedIncidents.MatchesResource(resource, metric)),
            Is.EquivalentTo(expected));
    }

    private static TestCaseData Case(string resource, params CaptureMetric[] expected) =>
        new TestCaseData(resource, expected).SetArgDisplayNames(resource.Length == 0 ? "any" : resource);
}
