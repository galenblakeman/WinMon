using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Mcp.Tests;

[TestFixture]
public sealed class CaptureReportsCharacterizationTests
{
    private static readonly DateTimeOffset Fired = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private string _folder = "";

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("WinMonMcpCapture-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_folder, true);
    }

    [TestCase(CaptureMetric.Cpu, "cpu")]
    [TestCase(CaptureMetric.Memory, "memory")]
    [TestCase(CaptureMetric.ApplicationMemory, "memory")]
    [TestCase(CaptureMetric.ServiceMemory, "memory")]
    [TestCase(CaptureMetric.PrimaryDisk, "disk1")]
    [TestCase(CaptureMetric.SecondaryDisk, "disk2")]
    [TestCase(CaptureMetric.Network, "network")]
    [TestCase(CaptureMetric.ApplicationNetwork, "network")]
    [TestCase(CaptureMetric.ServiceNetwork, "network")]
    [TestCase(CaptureMetric.Gpu, "gpu")]
    [TestCase(CaptureMetric.Process, "process")]
    [TestCase(CaptureMetric.ApplicationCpu, "process")]
    [TestCase(CaptureMetric.ServiceCpu, "process")]
    [TestCase(CaptureMetric.CpuTemperature, "cpu-temperature")]
    [TestCase(CaptureMetric.GpuTemperature, "gpu-temperature")]
    [TestCase(CaptureMetric.PrimaryDiskTemperature, "disk1-temperature")]
    [TestCase(CaptureMetric.SecondaryDiskTemperature, "disk2-temperature")]
    [TestCase(CaptureMetric.CpuPerformanceLimited, "cpu-limit")]
    [TestCase(CaptureMetric.GpuThermalLimited, "gpu-limit")]
    [TestCase(CaptureMetric.PrimaryDiskLatency, "disk1-latency")]
    [TestCase(CaptureMetric.SecondaryDiskLatency, "disk2-latency")]
    public void ReportNameUsesStableMetricToken(CaptureMetric metric, string expectedToken)
    {
        Assert.That(CaptureReports.FileName(Fired, metric), Does.EndWith($"_{expectedToken}.txt"));
    }

    [Test]
    public void IncidentLookupIncludesExactWindowEdges()
    {
        var (_, bundle) = WriteCapture(Fired);

        Assert.Multiple(() =>
        {
            Assert.That(CaptureReports.FindIncidentsCovering(_folder, Fired.AddSeconds(-30).UtcTicks - 1), Is.Empty);
            Assert.That(CaptureReports.FindIncidentsCovering(_folder, Fired.AddSeconds(-30).UtcTicks),
                Is.EqualTo(new[] { bundle }));
            Assert.That(CaptureReports.FindIncidentsCovering(_folder, Fired.AddSeconds(16).UtcTicks),
                Is.EqualTo(new[] { bundle }));
            Assert.That(CaptureReports.FindIncidentsCovering(_folder, Fired.AddSeconds(16).UtcTicks + 1), Is.Empty);
        });
    }

    [Test]
    public void IncidentLookupRequiresValidReportAndMatchingPlainBundle()
    {
        var (report, bundle) = WriteCapture(Fired);
        var malformed = Path.Combine(_folder, "WinMon-capture_foreign.txt");
        File.WriteAllText(malformed, "");
        var impossibleDate = Path.Combine(_folder, "WinMon-capture_2026-02-30_12-00-00_o+0000_cpu.txt");
        File.WriteAllText(impossibleDate, CaptureReports.FirstLine(Guid.NewGuid()));
        File.SetAttributes(bundle, FileAttributes.Hidden);
        try
        {
            Assert.That(CaptureReports.FindIncidentsCovering(_folder, Fired.UtcTicks), Is.Empty);
        }
        finally
        {
            File.SetAttributes(bundle, FileAttributes.Normal);
        }

        File.WriteAllText(report, "foreign file");
        Assert.That(CaptureReports.FindIncidentsCovering(_folder, Fired.UtcTicks), Is.Empty);
        Assert.That(CaptureReports.FindIncidentsCovering(Path.Combine(_folder, "missing"), Fired.UtcTicks), Is.Empty);
    }

    [Test]
    public void PruneRemovesOnlyOlderReportAndItsCompanion()
    {
        var (oldReport, oldBundle) = WriteCapture(Fired);
        var (newReport, newBundle) = WriteCapture(Fired.AddSeconds(1));
        var foreign = Path.Combine(_folder, CaptureReports.FileName(Fired.AddSeconds(2), CaptureMetric.Cpu));
        File.WriteAllText(foreign, "foreign file");

        CaptureReports.Prune(_folder, 1);

        Assert.That(Directory.GetFiles(_folder), Is.EquivalentTo(new[] { newReport, newBundle, foreign }));
        Assert.That(File.Exists(oldReport), Is.False);
        Assert.That(File.Exists(oldBundle), Is.False);
    }

    [TestCase(CaptureMetric.CommitUtilizationPercent)]
    [TestCase(CaptureMetric.PagingReadsPerSecond)]
    [TestCase(CaptureMetric.NetworkProbeLatency)]
    [TestCase(CaptureMetric.NetworkProbeTimeout)]
    public void NewCaptureMetricsCanBeListedOpenedByTimeAndPruned(CaptureMetric metric)
    {
        var (report, bundle) = WriteCapture(Fired, metric);
        Assert.That(CaptureReports.Find(_folder), Is.EqualTo(new[] { report }));
        Assert.That(CaptureReports.FindIncidentsCovering(_folder, Fired.UtcTicks), Is.EqualTo(new[] { bundle }));
        CaptureReports.Prune(_folder, 0);
        Assert.That(Directory.GetFiles(_folder), Is.Empty);
    }

    private (string Report, string Bundle) WriteCapture(DateTimeOffset timestamp, CaptureMetric metric = CaptureMetric.Cpu)
    {
        var id = Guid.NewGuid();
        var report = CaptureReports.Write(_folder, timestamp, metric, CaptureReports.FirstLine(id) + Environment.NewLine);
        var bundle = CaptureReports.IncidentPath(report, id.ToString("N"));
        File.WriteAllText(bundle, "saved incident");
        return (report, bundle);
    }
}
