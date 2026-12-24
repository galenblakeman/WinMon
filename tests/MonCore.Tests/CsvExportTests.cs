using System.Diagnostics;
using System.Globalization;
using System.Text;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
[Category("Integration")]
public sealed class CsvExportTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 25, 15, 30, 0, TimeSpan.FromHours(-5));
    private string _directory = null!;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "WinMon.CsvExportTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_directory, true);
    }

    [Test]
    public void ResourceHistory_UsesInvariantRawValuesAndPreservesUnavailableGaps()
    {
        var sample = new MonitorSample(Start, 31.5, [], 0)
        {
            IntervalSeconds = 1,
            Resources = new ResourceSample
            {
                UsedMemoryBytes = 1_048_576, TotalMemoryBytes = 2_097_152,
                PagingReadsPerSecond = 12.5, StandbyBytes = 3_000, ModifiedBytes = 4_000,
                FreeBytes = 5_000, CompressionStoreBytes = 6_000,
                DiskName = "C:", DiskReadBytesPerSecond = 1250.5,
                NetworkName = "Wi-Fi", ReceiveBytesPerSecond = 10.25
            }
        };
        var gap = new MonitorSample(Start.AddSeconds(1), null, [], 0, true);
        var path = Path.Combine(_directory, "resources.csv");
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            CsvExport.Write(path, CsvExportKind.ResourceHistory, [sample, gap], [], Start, 0, 0);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        var rows = File.ReadAllLines(path);
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Length.EqualTo(3));
            Assert.That(rows[0], Does.Contain("memory_used_bytes"));
            Assert.That(rows[0],
                Does.Contain(
                    "paging_reads_per_second,standby_bytes,modified_bytes,free_bytes,compression_store_bytes"));
            Assert.That(rows[1], Does.Contain("2026-10-25T20:30:00.0000000Z,false,1,31.5"));
            Assert.That(rows[1], Does.Contain(",1048576,2097152,"));
            Assert.That(rows[1], Does.Contain(",12.5,3000,4000,5000,6000,"));
            Assert.That(rows[1], Does.Contain(",1250.5,"));
            Assert.That(rows[2], Does.StartWith("2026-10-25T20:30:01.0000000Z,true,0,,"));
            Assert.That(File.ReadAllBytes(path).Take(3), Is.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }));
        });
    }

    [Test]
    public void ProcessSamples_QuotesTextAndNeutralizesSpreadsheetFormula()
    {
        var process = new ProcessUsage(42, 123, "=HYPERLINK(\"x,y\")", 12.5, 1024, 2.5)
        {
            ImagePath = "C:\\a,\"b\"\napp.exe", HasAppWindow = true, GpuMemoryBytes = 4096
        };
        var sample = new MonitorSample(Start, 12.5, [process], 0) { CompactedProcesses = 7 };
        var path = Path.Combine(_directory, "processes.csv");
        CsvExport.Write(path, CsvExportKind.ProcessSamples, [sample], [], Start, 0, 0);

        var content = File.ReadAllText(path, Encoding.UTF8);
        Assert.Multiple(() =>
        {
            Assert.That(content, Does.Contain("\"'=HYPERLINK(\"\"x,y\"\")\""));
            Assert.That(content, Does.Contain("C:\\a,\"\"b\"\"\napp.exe"));
            Assert.That(content, Does.Contain(",12.5,,1024,,2.5,,,true,7,4096"));
            Assert.That(File.ReadLines(path).First(), Does.EndWith(",sample_compacted_processes,gpu_memory_bytes"));
        });
    }

    [Test]
    public void UsageTotals_IncludeExitedAppsAndNotAttributedTime()
    {
        var app = new AppUsage("app-key", "Example", "C:\\example.exe", "Example app", "Publisher",
            20_000_000, 1234.5, null, 2, 0, true, SampleKey.Of(new MonitorSample(Start, 1, [], 0)));
        var other = new AppUsage(UsageLedger.OtherAppsKey, "", "", "", "", 0, 0, null, 1, 0, false, null);
        var path = Path.Combine(_directory, "usage.csv");
        CsvExport.Write(path, CsvExportKind.UsageTotals, [], [app, other], Start, 40_000_000, 10_000_000);

        var rows = File.ReadAllLines(path);
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Length.EqualTo(4));
            Assert.That(rows[1], Does.Contain(",2,50,1234.5,,2,0,true,"));
            Assert.That(rows[2], Does.Contain(",other_apps,Other apps,"));
            Assert.That(rows[3], Does.Contain("not_attributed,,,,,1,25"));
            Assert.That(rows[3], Does.EndWith(",true"));
            Assert.That(File.ReadAllText(path), Does.Not.Contain('\0'));
        });
    }

    [TestCase(-3600)]
    [TestCase(3600)]
    public void SelectSamples_UsesElapsedTimeAcrossClockChanges(int clockChangeSeconds)
    {
        var samples = new[]
        {
            new MonitorSample(Start, 1, [], 0, MonotonicTimestamp: Stopwatch.Frequency),
            new MonitorSample(Start.AddSeconds(60), 1, [], 0, MonotonicTimestamp: 61 * Stopwatch.Frequency),
            new MonitorSample(Start.AddSeconds(61), 1, [], 0, MonotonicTimestamp: 62 * Stopwatch.Frequency),
            new MonitorSample(Start.AddSeconds(120 + clockChangeSeconds), 1, [], 0,
                MonotonicTimestamp: 121 * Stopwatch.Frequency)
        };

        Assert.That(CsvExport.SelectSamples(samples, 60), Is.EqualTo(samples[1..]));
    }

    [Test]
    public void SelectSamples_UsesLatestRetainedTimeAndIncludesBoundary()
    {
        var samples = new[]
        {
            new MonitorSample(Start, 1, [], 0),
            new MonitorSample(Start.AddSeconds(1), 1, [], 0),
            new MonitorSample(Start.AddSeconds(3), 1, [], 0)
        };
        Assert.Multiple(() =>
        {
            Assert.That(CsvExport.SelectSamples(samples, null), Is.SameAs(samples));
            Assert.That(CsvExport.SelectSamples(samples, 2), Is.EqualTo(samples[1..]));
        });
    }

    [Test]
    public void Services_ExportsStoppedAndSharedServicesWithHostMetricsAndAvailability()
    {
        var host = new ProcessUsage(42, 123, "host", 12.5) { PrivateBytes = 1024 };
        var sample = new MonitorSample(Start, 12.5, [], 0);
        var running = new ServiceObservation("=service", "Shared, service", 4, 42, 1);
        var stopped = new ServiceObservation("stopped", "Stopped", 1, 0, 0);
        ServiceFrame[] frames =
        [
            new(sample,
            [
                new("shared", [running, running with { Name = "second" }], host, [host]),
                new("stopped", [stopped], null, [])
            ]),
            new(sample, [], false), new(sample, [])
        ];
        var path = Path.Combine(_directory, "services.csv");
        CsvExport.Write(path, CsvExportKind.Services, [], [], Start, 0, 0, frames);
        var rows = File.ReadAllLines(path);
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Length.EqualTo(6));
            Assert.That(rows[1], Does.Contain(",true,'=service,\"Shared, service\",4,42,1,true,123,host,,12.5,1024,"));
            Assert.That(rows[3], Does.EndWith(",true,stopped,Stopped,1,0,0,false,,,,,,"));
            Assert.That(rows[4], Does.Contain(",false,,,,,,,,,,,,"));
            Assert.That(rows[5], Does.Contain(",true,,,,,,,,,,,,"));
            Assert.That(rows.All(row => row.Replace("\"Shared, service\"", "shared").Split(',').Length == 14), Is.True);
        });
    }

    [Test]
    public void NetworkTraffic_PreservesQualityAndLifetimesWithoutDuplicatingEndpoints()
    {
        var sample = new MonitorSample(Start, 1, [], 0);
        var owner = new ProcessUsage(42, 123, "@owner", 0) { ImagePath = "C:\\app.exe" };
        var network = new ProcessNetworkFrame(100, 10, ProcessNetworkQuality.Incomplete,
            [new(42, 123, 1024, 512, 10.5, null), new(42, 999, 0, 0, null, null)]) { Owners = [owner] };
        var path = Path.Combine(_directory, "traffic.csv");
        CsvExport.Write(path, CsvExportKind.NetworkTraffic, [], [], Start, 0, 0, connections:
        [
            new(sample, null, [], network), new(sample, null, [], null),
            new(sample, null, [], network with { Quality = ProcessNetworkQuality.Unavailable })
        ]);
        var rows = File.ReadAllLines(path);
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Length.EqualTo(6));
            Assert.That(rows[1], Does.EndWith(",4,42,123,'@owner,C:\\app.exe,1024,512,10.5,"));
            Assert.That(rows[2], Does.EndWith(",4,42,999,,,0,0,,"));
            Assert.That(rows[3], Does.EndWith(",16,,,,,,,,"));
            Assert.That(rows[4], Does.EndWith(",16,42,123,'@owner,C:\\app.exe,1024,512,,"));
            Assert.That(rows.All(row => row.Split(',').Length == 10), Is.True);
        });
    }

    [Test]
    public void NetworkTraffic_FindsOwnersOfPortableLifetimes()
    {
        var sample = new MonitorSample(Start, 1, [], 0);
        var owner = new ProcessUsage(42, 123, "worker", 0)
            { ImagePath = "/usr/bin/worker", LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds };
        var network = new ProcessNetworkFrame(100, 10, ProcessNetworkQuality.None,
            [new(42, 123, 1024, 512, null, null) { LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds }])
            { Owners = [owner] };
        var path = Path.Combine(_directory, "portable-traffic.csv");
        CsvExport.Write(path, CsvExportKind.NetworkTraffic, [], [], Start, 0, 0,
            connections: [new(sample, null, [], network)]);
        Assert.That(File.ReadAllLines(path)[1], Does.Contain(",42,123,worker,/usr/bin/worker,1024,512,"));
    }

    [Test]
    public void UsagePeriod_ExportsSelectedTotalsWithEndAndCoverage()
    {
        var app = new AppUsage("app", "App", "", "", "", 10_000_000, 20, null, 1, 0, true, null);
        var period = new UsagePeriod([app], 20_000_000, 10_000_000, Start, Start.AddSeconds(2), false);
        var path = Path.Combine(_directory, "period.csv");
        CsvExport.Write(path, CsvExportKind.UsageTotals, [], [], Start, 0, 0, usagePeriod: period);
        var rows = File.ReadAllLines(path);
        Assert.Multiple(() =>
        {
            Assert.That(rows[0], Does.EndWith(",until_utc,coverage_complete"));
            Assert.That(rows[1], Does.Contain(",1,50,20,"));
            Assert.That(rows[1], Does.EndWith(",2026-10-25T20:30:02.0000000Z,false"));
        });
    }

    [Test]
    public void CalendarUsageExportsUnknownRunningCountsAndLabelsDailyObservations()
    {
        var app = new AppUsage("app", "App", "", "", "", 10_000_000, 20, null, 2, 0, true, null);
        var period = new UsagePeriod([app], 20_000_000, 10_000_000, Start, Start.AddDays(7), false) { Archived = true };
        var path = Path.Combine(_directory, "calendar.csv");
        CsvExport.Write(path, CsvExportKind.UsageTotals, [], [], Start, 0, 0, usagePeriod: period);
        var rows = File.ReadAllLines(path);
        Assert.That(rows[0], Does.Contain("daily_lifetime_observations"));
        Assert.That(rows[1].Split(',')[11], Is.Empty);
    }

    [Test]
    public void TrendsKeepAmbiguousMinutesBlankAndLeaveOutHiddenSensors()
    {
        var minute = new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero);
        ResourceTrendBucket[] buckets =
        [
            new(minute, new Dictionary<ResourceTrendMetric, ResourceTrendValue>
            {
                [ResourceTrendMetric.CpuTemperature] = new(4200, 60, 50, 70, "", ResourceTrendBreak.None),
                [ResourceTrendMetric.CpuPerformanceLimited] = new(60, 60, 0, 1, "", ResourceTrendBreak.None),
                [ResourceTrendMetric.Cpu] = new(1200, 60, 5, 90, "", ResourceTrendBreak.CollectionRestart)
                    { PeakUtcTicks = minute.AddSeconds(30).UtcTicks },
                [ResourceTrendMetric.Gpu] = new(600, 60, 1, 20, "", ResourceTrendBreak.ResourceChanged)
                    { DeviceLabel = "=GPU, 1" }
            })
        ];
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid() + ".csv");
        try
        {
            CsvExport.WriteTrends(path, buckets, includeSensors: false);
            var lines = File.ReadAllLines(path);
            Assert.That(lines, Is.EqualTo(new[]
            {
                "minute_utc,resource,average,minimum,maximum,peak_utc,observed_seconds,device,break",
                "2026-07-01T10:00:00.0000000Z,cpu_percent,20,5,90,2026-07-01T10:00:30.0000000Z,60,,collection_restarted",
                "2026-07-01T10:00:00.0000000Z,gpu_percent,,,,,60,\"'=GPU, 1\",device_changed",
                "2026-07-01T10:00:00.0000000Z,cpu_performance_limited,,0,1,,60,,"
            }));
            CsvExport.WriteTrends(path, buckets, includeSensors: true);
            Assert.That(File.ReadAllText(path), Does.Contain("cpu_temperature_celsius,,50,70"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void TrendsNameEveryMetricWithItsUnit()
    {
        var names = new Dictionary<ResourceTrendMetric, string>
        {
            [ResourceTrendMetric.Cpu] = "cpu_percent",
            [ResourceTrendMetric.MemoryBytes] = "memory_used_bytes",
            [ResourceTrendMetric.MemoryPercent] = "memory_used_percent",
            [ResourceTrendMetric.PrimaryDiskActive] = "disk_active_percent",
            [ResourceTrendMetric.PrimaryDiskRead] = "disk_read_bytes_per_second",
            [ResourceTrendMetric.PrimaryDiskWrite] = "disk_write_bytes_per_second",
            [ResourceTrendMetric.SecondaryDiskActive] = "secondary_disk_active_percent",
            [ResourceTrendMetric.SecondaryDiskRead] = "secondary_disk_read_bytes_per_second",
            [ResourceTrendMetric.SecondaryDiskWrite] = "secondary_disk_write_bytes_per_second",
            [ResourceTrendMetric.Receive] = "network_receive_bytes_per_second",
            [ResourceTrendMetric.Send] = "network_send_bytes_per_second",
            [ResourceTrendMetric.Gpu] = "gpu_percent",
            [ResourceTrendMetric.CpuTemperature] = "cpu_temperature_celsius",
            [ResourceTrendMetric.GpuTemperature] = "gpu_temperature_celsius",
            [ResourceTrendMetric.PrimaryDiskTemperature] = "disk_temperature_celsius",
            [ResourceTrendMetric.SecondaryDiskTemperature] = "secondary_disk_temperature_celsius",
            [ResourceTrendMetric.CpuPerformanceLimited] = "cpu_performance_limited",
            [ResourceTrendMetric.GpuThermalLimited] = "gpu_thermal_limited",
            [ResourceTrendMetric.PrimaryDiskLatency] = "disk_latency_milliseconds",
            [ResourceTrendMetric.SecondaryDiskLatency] = "secondary_disk_latency_milliseconds",
            [ResourceTrendMetric.CommitUtilizationPercent] = "commit_utilization_percent",
            [ResourceTrendMetric.PagingReadsPerSecond] = "paging_reads_per_second",
            [ResourceTrendMetric.CpuFanRpm] = "cpu_fan_rpm"
        };
        Assert.That(names.Keys, Is.EquivalentTo(Enum.GetValues<ResourceTrendMetric>()), "Name every exported metric.");
        var value = new ResourceTrendValue(60, 60, 1, 1, "", ResourceTrendBreak.None);
        var path = Path.Combine(_directory, "metrics.csv");
        CsvExport.WriteTrends(path, [new(Start, names.Keys.ToDictionary(metric => metric, _ => value))], true);
        Assert.That(File.ReadAllLines(path).Skip(1).Select(row => row.Split(',')[1]),
            Is.EqualTo(names.OrderBy(pair => pair.Key).Select(pair => pair.Value)));
    }

    [Test]
    public void ActivityOnlyUsageLeavesUnrecordedTotalsBlankInsteadOfZero()
    {
        var app = new AppUsage("app", "App", "", "", "", 10_000_000, 20, null, 0, 0, true, null);
        var period = new UsagePeriod([app], 0, 0, Start, Start.AddHours(12), false)
            { Archived = true, ActivityOnly = true };
        var path = Path.Combine(_directory, "rolling.csv");
        CsvExport.Write(path, CsvExportKind.UsageTotals, [], [], Start, 0, 0, usagePeriod: period);
        var rows = File.ReadAllLines(path).Select(row => row.Split(',')).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(rows[1][6], Is.EqualTo("1"));
            Assert.That(rows[1][7], Is.Empty, "share");
            Assert.That(rows[1][10], Is.Empty, "process counts");
            Assert.That(rows[2][6], Is.Empty, "not attributed CPU time");
        });
    }

    [Test]
    public void FailedWrite_PreservesExistingFileAndRemovesTemporaryFile()
    {
        var path = Path.Combine(_directory, "existing.csv");
        File.WriteAllText(path, "original");

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CsvExport.Write(path, (CsvExportKind)99, [], [], Start, 0, 0));
        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(path), Is.EqualTo("original"));
            Assert.That(Directory.GetFiles(_directory), Is.EqualTo([path]));
        });
    }
}