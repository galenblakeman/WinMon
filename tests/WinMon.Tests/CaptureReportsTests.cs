using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[Category("Integration")]
public sealed class CaptureReportsTests
{
    [Test]
    [Apartment(ApartmentState.STA)]
    public void ScopedSettingsRoundTripAndRequireAnEnabledTarget()
    {
        var preferences = new AutoCapturePreferences
        {
            Rules = CaptureRuleSetting.Defaults.Select(r =>
                    r.Metric == CaptureMetric.ApplicationCpu ? r with { Enabled = true, Target = "worker.exe" } : r)
                .ToArray()
        };
        var section = new AutoCaptureSection(preferences, _folder, "C:", null);
        var result = section.Read(out var error, out _);
        Assert.That(error, Is.Null);
        Assert.That(result!.Rules.Single(r => r.Metric == CaptureMetric.ApplicationCpu).Target,
            Is.EqualTo("worker.exe"));
        var invalid =
            new AutoCaptureSection(
                preferences with { Rules = preferences.Rules.Select(r => r with { Target = "" }).ToArray() }, _folder,
                "C:", null);
        Assert.That(invalid.Read(out error, out var control), Is.Null);
        Assert.That(error, Is.EqualTo(Strings.CaptureTargetRequired));
        Assert.That(control, Is.TypeOf<TextBox>());
    }

    private static readonly DateTimeOffset Fired = new(2026, 10, 24, 14, 3, 12, TimeSpan.Zero);

    private static readonly (CaptureMetric Metric, string Token)[] StoredFileTokens =
    [
        (CaptureMetric.Cpu, "cpu"), (CaptureMetric.Memory, "memory"),
        (CaptureMetric.PrimaryDisk, "disk1"), (CaptureMetric.SecondaryDisk, "disk2"),
        (CaptureMetric.Network, "network"), (CaptureMetric.Gpu, "gpu"),
        (CaptureMetric.Process, "process"), (CaptureMetric.ApplicationCpu, "process"),
        (CaptureMetric.ApplicationMemory, "memory"), (CaptureMetric.ApplicationNetwork, "network"),
        (CaptureMetric.ServiceCpu, "process"), (CaptureMetric.ServiceMemory, "memory"),
        (CaptureMetric.ServiceNetwork, "network"), (CaptureMetric.CpuTemperature, "cpu-temperature"),
        (CaptureMetric.GpuTemperature, "gpu-temperature"),
        (CaptureMetric.PrimaryDiskTemperature, "disk1-temperature"),
        (CaptureMetric.SecondaryDiskTemperature, "disk2-temperature"),
        (CaptureMetric.CpuPerformanceLimited, "cpu-limit"),
        (CaptureMetric.GpuThermalLimited, "gpu-limit"),
        (CaptureMetric.PrimaryDiskLatency, "disk1-latency"),
        (CaptureMetric.SecondaryDiskLatency, "disk2-latency"),
        (CaptureMetric.CommitUtilizationPercent, "memory-commit"), (CaptureMetric.PagingReadsPerSecond, "paging-reads"),
        (CaptureMetric.NetworkProbeLatency, "probe-latency"), (CaptureMetric.NetworkProbeTimeout, "probe-timeout"),
        (CaptureMetric.AppNotResponding, "not-responding")
    ];
    private string _folder = "";

    [Test]
    public void FileNameTokensRemainStableForEveryStoredCaptureMetric()
    {
        Assert.That(StoredFileTokens.Select(row => row.Metric), Is.EquivalentTo(Enum.GetValues<CaptureMetric>()));
        foreach (var (metric, token) in StoredFileTokens)
            Assert.That(CaptureReports.Token(metric), Is.EqualTo(token), metric.ToString());
    }

    [Test]
    public void TargetedCaptureMetricNamesIdentifyApplicationAndServiceScope()
    {
        var sample = new ResourceSample();
        Assert.Multiple(() =>
        {
            Assert.That(CaptureReportText.MetricName(CaptureMetric.ApplicationCpu, sample),
                Is.EqualTo(Strings.CaptureAppCpu));
            Assert.That(CaptureReportText.MetricName(CaptureMetric.ApplicationMemory, sample),
                Is.EqualTo(Strings.CaptureAppMemory));
            Assert.That(CaptureReportText.MetricName(CaptureMetric.ApplicationNetwork, sample),
                Is.EqualTo(Strings.CaptureAppNetwork));
            Assert.That(CaptureReportText.MetricName(CaptureMetric.ServiceCpu, sample),
                Is.EqualTo(Strings.CaptureServiceCpu));
            Assert.That(CaptureReportText.MetricName(CaptureMetric.ServiceMemory, sample),
                Is.EqualTo(Strings.CaptureServiceMemory));
            Assert.That(CaptureReportText.MetricName(CaptureMetric.ServiceNetwork, sample),
                Is.EqualTo(Strings.CaptureServiceNetwork));
        });
    }

    [Test]
    public void NetworkValues_DisplayByteRatesForStoredMegabitValues()
    {
        Assert.That(CaptureReportText.Value(CaptureMetric.Network, 8), Is.EqualTo("1 MB/s"));
    }

    [Test]
    public void CaptureValuesUseTheirRecordedUnits()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CaptureReportText.Value(CaptureMetric.CpuTemperature, 85),
                Is.EqualTo(Strings.Format(Strings.TemperatureCelsiusValue, "85")));
            Assert.That(CaptureReportText.Value(CaptureMetric.GpuThermalLimited, 1), Is.EqualTo(Strings.SettingsOn));
            Assert.That(CaptureReportText.Value(CaptureMetric.GpuThermalLimited, 0), Is.EqualTo(Strings.SettingsOff));
            Assert.That(CaptureReportText.Value(CaptureMetric.PagingReadsPerSecond, 7),
                Is.EqualTo("7 " + Strings.CaptureReadsPerSecond));
            Assert.That(CaptureReportText.Value(CaptureMetric.NetworkProbeTimeout, 1),
                Is.EqualTo(Strings.NetworkProbeTimedOut));
            Assert.That(CaptureReportText.Value(CaptureMetric.ApplicationMemory, 1), Is.EqualTo(UsageText.Bytes(1_048_576)));
        });
    }

    [SetUp]
    public void CreateFolder()
    {
        _folder = Path.Combine(Path.GetTempPath(), "WinMon.CaptureReportsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public void DeleteFolder()
    {
        foreach (var file in Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_folder, true);
    }

    [TestCase("en")]
    [TestCase("ja")]
    [TestCase("ar-SA")]
    public void FileName_IsTheSameInEveryCulture(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            var local = Fired.ToLocalTime();
            var time = local.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
            var offset = local.ToString("zzz", CultureInfo.InvariantCulture).Replace(":", "");
            Assert.That(CaptureReports.FileName(Fired, CaptureMetric.SecondaryDisk, 3),
                Is.EqualTo($"WinMon-capture_{time}_o{offset}_disk2_3.txt"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Test]
    public void Write_ReportsInTheSameSecondGetNumberedNames()
    {
        var first = CaptureReports.Write(_folder, Fired, CaptureMetric.Cpu, Report());
        var second = CaptureReports.Write(_folder, Fired, CaptureMetric.Cpu, Report());

        Assert.Multiple(() =>
        {
            Assert.That(Path.GetFileName(second), Is.EqualTo(CaptureReports.FileName(Fired, CaptureMetric.Cpu, 2)));
            Assert.That(CaptureReports.Find(_folder), Is.EqualTo(new[] { second, first }), "Newest first.");
        });
    }

    [Test]
    public void Write_DoesNotOverwriteAnUnrelatedFileWithTheFirstAvailableName()
    {
        var collision = Save(CaptureReports.FileName(Fired, CaptureMetric.Cpu), "Personal notes\n");

        var report = CaptureReports.Write(_folder, Fired, CaptureMetric.Cpu, Report());

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(collision), Is.EqualTo("Personal notes\n"));
            Assert.That(Path.GetFileName(report), Is.EqualTo(CaptureReports.FileName(Fired, CaptureMetric.Cpu, 2)));
            Assert.That(CaptureReports.Find(_folder), Is.EqualTo(new[] { report }),
                "A matching name alone does not make the unrelated file a report.");
        });
    }

    [Test]
    public void Prune_DeletesOnlyGenuineReportsBeyondTheLimit()
    {
        var reports = Enumerable.Range(0, 5)
            .Select(i => CaptureReports.Write(_folder, Fired.AddMinutes(i), CaptureMetric.Gpu, Report())).ToArray();
        // File times must not decide the order: make the newest report look oldest.
        File.SetLastWriteTimeUtc(reports[^1], new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var survivors = new List<string>
        {
            Save("notes.txt", Report()),
            Save(CaptureReports.FileName(Fired.AddDays(-1), CaptureMetric.Cpu), "Not a WinMon report\n"),
            Save("WinMon-capture_2026-10-24_cpu.txt", Report()),
            Save("renamed-report.txt", Report()),
            Save(CaptureReports.FileName(Fired.AddDays(-2), CaptureMetric.Cpu), Report(), FileAttributes.ReadOnly),
            Save(CaptureReports.FileName(Fired.AddDays(-3), CaptureMetric.Cpu), Report(), FileAttributes.Hidden),
            Save(CaptureReports.FileName(Fired.AddDays(-4), CaptureMetric.Cpu), Report(), FileAttributes.System)
        };
        var nested = Path.Combine(_folder, "older");
        Directory.CreateDirectory(nested);
        var deep = Path.Combine(nested, CaptureReports.FileName(Fired.AddDays(-5), CaptureMetric.Cpu));
        File.WriteAllText(deep, Report());
        survivors.Add(deep);

        CaptureReports.Prune(_folder, 2);

        Assert.Multiple(() =>
        {
            Assert.That(reports.Where(File.Exists), Is.EqualTo(reports[^2..]), "The two newest by name survive.");
            Assert.That(survivors.Where(path => !File.Exists(path)), Is.Empty);
            Assert.That(CaptureReports.Find(_folder), Has.Count.EqualTo(2), "Only genuine reports are counted.");
        });
    }

    [Test]
    public void Prune_RemovesTheMatchingAutomaticIncidentAndKeepsOtherIncidents()
    {
        var id = Guid.NewGuid();
        var report = CaptureReports.Write(_folder, Fired, CaptureMetric.GpuTemperature,
            CaptureReports.FirstLine(id) + "\n");
        var incident = CaptureReports.IncidentPath(report, id.ToString("N"));
        var manual = Path.ChangeExtension(report, ".wmincident");
        var differentId = CaptureReports.IncidentPath(report, Guid.NewGuid().ToString("N"));
        foreach (var path in new[] { incident, manual, differentId }) File.WriteAllText(path, "sentinel");
        var newest = CaptureReports.Write(_folder, Fired.AddSeconds(1), CaptureMetric.Cpu, Report());

        CaptureReports.Prune(_folder, 1);

        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(report), Is.False);
            Assert.That(File.Exists(incident), Is.False);
            Assert.That(File.ReadAllText(manual), Is.EqualTo("sentinel"));
            Assert.That(File.ReadAllText(differentId), Is.EqualTo("sentinel"));
            Assert.That(CaptureReports.Find(_folder), Is.EqualTo(new[] { newest }));
        });
    }

    [Test]
    public void LatencyReportShowsMillisecondsAndKeepsTheDiskAttributionDisclaimer()
    {
        var sample = Sample(1, 0, 20) with
        {
            Resources = new ResourceSample { DiskName = "C:", DiskResponseSeconds = .040 }
        };
        var fired = new CaptureFired(new(CaptureMetric.PrimaryDiskLatency, true, 25, 1), sample, sample, 40, [40]);
        var id = Guid.NewGuid();
        var snapshot = CaptureReportText.Snapshot(fired, [sample], CaptureReportText.AppLimit, true);
        var report = CaptureReportText.Report(fired, id, snapshot);
        var path = CaptureReports.Write(_folder, sample.Timestamp, fired.Rule.Metric, report);
        Assert.Multiple(() =>
        {
            Assert.That(report, Does.Contain(CaptureReportText.Latency(40)));
            Assert.That(report, Does.Contain(Strings.AutoCaptureIoDisclaimer));
            Assert.That(CaptureReports.Find(_folder), Is.EqualTo(new[] { path }));
        });
    }

    [Test]
    public void Find_IgnoresUnicodeDigitsInCopyNumber()
    {
        var genuine = CaptureReports.Write(_folder, Fired, CaptureMetric.Cpu, Report());
        var lookalike = Save("WinMon-capture_2026-10-24_10-00-00_cpu_1٢.txt", Report());
        var invalidOffset = Save("WinMon-capture_2026-10-24_10-00-00_o+9999_cpu.txt", Report());
        var outOfRange = Save("WinMon-capture_0001-01-01_00-00-00_o+1400_cpu.txt", Report());

        Assert.That(CaptureReports.Find(_folder), Is.EqualTo(new[] { genuine }));
        CaptureReports.Prune(_folder, 0);
        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(lookalike), Is.True);
            Assert.That(File.Exists(invalidOffset), Is.True);
            Assert.That(File.Exists(outOfRange), Is.True);
        });
    }

    [Test]
    public void Find_OrdersRepeatedLocalHourByOffset()
    {
        var firstHour = Save("WinMon-capture_2026-11-01_01-50-00_o-0500_cpu.txt", Report());
        var secondHour = Save("WinMon-capture_2026-11-01_01-10-00_o-0600_cpu.txt", Report());

        Assert.That(CaptureReports.Find(_folder), Is.EqualTo(new[] { secondHour, firstHour }));
        CaptureReports.Prune(_folder, 1);
        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(secondHour), Is.True);
            Assert.That(File.Exists(firstHour), Is.False);
        });
    }

    [Test]
    public void Find_StillRecognizesOlderNamesWithoutAnOffset()
    {
        var olderTime = Fired.AddDays(-1).ToLocalTime().ToString("yyyy-MM-dd_HH-mm-ss",
            CultureInfo.InvariantCulture);
        var older = Save($"WinMon-capture_{olderTime}_cpu.txt", Report());
        var newer = CaptureReports.Write(_folder, Fired, CaptureMetric.Cpu, Report());

        Assert.That(CaptureReports.Find(_folder), Is.EqualTo(new[] { newer, older }));
    }

    [Test]
    public void Report_StartsWithTheFixedLineAndDisclaimsDiskAttribution()
    {
        var id = Guid.NewGuid();
        var history = Enumerable.Range(0, 10).Select(i => Sample(i, 40, 99)).ToArray();
        var fired = new CaptureFired(new CaptureRuleSetting(CaptureMetric.PrimaryDisk, true, 95, 3), history[^1],
            history[^2], 99, [97, 99, 98]);

        var snapshot = CaptureReportText.Snapshot(fired, history);
        var text = CaptureReportText.Report(fired, id, snapshot);

        Assert.Multiple(() =>
        {
            Assert.That(text.Split('\n')[0].TrimEnd('\r'), Is.EqualTo(CaptureReports.FirstLine(id)));
            Assert.That(text, Does.Contain(Strings.AutoCaptureIoDisclaimer));
            Assert.That(text, Does.Contain(Strings.AutoCaptureTotalIo));
            Assert.That(CaptureReportText.Notification(fired, snapshot), Does.Not.Contain("busy"),
                "Disk notifications name no process.");
        });
    }

    [Test]
    public void NetworkLeaders_GroupRatesAndUseExactLifetimeMetadata()
    {
        var sample = Sample(0, 40, 10);
        ProcessUsage[] owners =
        [
            new(1, 1, "slow", 90) { ImagePath = "C:\\slow.exe" },
            new(2, 2, "fast", 1) { ImagePath = "C:\\fast.exe" },
            new(3, 3, "fast", 1) { ImagePath = "C:\\fast.exe" }
        ];
        var network = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.Incomplete,
        [
            new(1, 1, 0, 0, 1, 1), new(2, 2, 0, 0, 2000, 1000),
            new(3, 3, 0, 0, 3000, 1000), new(1, 99, 0, 0, null, null)
        ]);
        var text = CaptureReportText.NetworkLeaders(new(sample, null, owners, network));
        Assert.Multiple(() =>
        {
            Assert.That(text.IndexOf("fast:", StringComparison.Ordinal),
                Is.LessThan(text.IndexOf("slow:", StringComparison.Ordinal)));
            Assert.That(text.Split("fast:"), Has.Length.EqualTo(2));
            Assert.That(text, Does.Contain("↓ " + ConnectionsView.NetworkRate(5000)));
            Assert.That(text, Does.Contain(Strings.Format(Strings.PID, 1) + ":"));
            Assert.That(text, Does.Contain(Strings.NetworkProcessMonitoringIncomplete));
            Assert.That(text, Does.Contain(Strings.ConnectionsRateTiming));
            Assert.That(CaptureReportText.NetworkLeaders(null),
                Does.Contain(Strings.NetworkProcessMonitoringUnavailable));
        });
    }

    [Test]
    public void NetworkReport_UsesPeakTrafficAndPreservesFallbackDisclaimer()
    {
        var sample = Sample(0, 40, 10);
        var fired = new CaptureFired(new CaptureRuleSetting(CaptureMetric.Network, true, 8, 1), sample, sample, 10,
            [10]);
        var snapshot = CaptureReportText.Snapshot(fired, [sample]);
        var capture = new ConnectionCapture(sample, null, sample.Processes,
            new(1, 1, ProcessNetworkQuality.Provisional, [new(2, 2, 1000, 500, 100, 50)]));
        var text = CaptureReportText.Report(fired, Guid.NewGuid(), snapshot, capture);
        Assert.That(text, Does.Contain("quiet: ↓ " + ConnectionsView.NetworkRate(100)));
        Assert.That(text, Does.Contain(Strings.AutoCaptureIoDisclaimer));
        var unavailable = capture with
        {
            Network = capture.Network! with { Quality = ProcessNetworkQuality.Unavailable }
        };
        Assert.That(CaptureReportText.NetworkLeaders(unavailable), Does.Not.Contain("quiet:"));
    }

    [Test]
    public void Notification_ShowsTheBusiestProcessInTheRulesOwnResource()
    {
        var history = Enumerable.Range(0, 5).Select(i => Sample(i, 40, 10)).ToArray();
        var memory = new CaptureFired(new CaptureRuleSetting(CaptureMetric.Memory, true, 90, 2), history[^1],
            history[^1], 95, [95, 95]);
        var trigger = history[^1].Processes.Single(p => p.Name == "quiet");
        var process = new CaptureFired(new CaptureRuleSetting(CaptureMetric.Process, true, 50, 2), history[^1],
            history[^1], 80, [80, 80], trigger);

        var memoryText = CaptureReportText.Notification(memory, CaptureReportText.Snapshot(memory, history));
        var processText = CaptureReportText.Notification(process, CaptureReportText.Snapshot(process, history));

        Assert.Multiple(() =>
        {
            Assert.That(memoryText, Does.EndWith($"busy {UsageText.Bytes(100_000_000)}"),
                "A memory rule shows the process's memory, not its CPU share.");
            Assert.That(processText, Does.EndWith("· quiet"),
                "A process rule's peak already gives that process's share of one core.");
        });
    }

    [Test]
    public void CanWrite_RejectsARelativeFolder()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AutoCaptureSection.CanWrite("Captures"), Is.False,
                "A relative folder would follow the current directory.");
            Assert.That(AutoCaptureSection.CanWrite(_folder), Is.True);
        });
    }

    [Test]
    public void Report_PutsTheTriggeringProcessFirst()
    {
        var history = Enumerable.Range(0, 5).Select(i => Sample(i, 40, 10)).ToArray();
        var trigger = history[^1].Processes.Single(p => p.Name == "quiet");
        var fired = new CaptureFired(new CaptureRuleSetting(CaptureMetric.Process, true, 50, 2), history[^1],
            history[^1], 80, [80, 80], trigger);

        var report = CaptureReportText.Snapshot(fired, history);

        Assert.That(report.Processes[0].Name, Is.EqualTo("quiet"));
    }

    [Test]
    public void Report_UsesTheCurrentTopSelectionsForProcessesAndConnections()
    {
        var peak = Sample(10, 90, 10) with
        {
            Processes = Enumerable.Range(1, 7).Select(index => new ProcessUsage(index, index, $"p{index}", index))
                .ToArray()
        };
        var fired = new CaptureFired(new CaptureRuleSetting(CaptureMetric.Cpu, true, 80, 1), peak, peak, 90, [90]);
        var endpoints = Enumerable.Range(1, 7).Select(index => new NetworkConnection(index, index,
            TransportProtocol.Tcp, new IPEndPoint(IPAddress.Loopback, 2000 + index),
            new IPEndPoint(IPAddress.Loopback, 3000 + index))).ToArray();
        var network = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.Provisional,
            Enumerable.Range(1, 7).Select(index => new ProcessNetworkReading(index, index, 0, 0, index, 0)).ToArray());
        var capture = new ConnectionCapture(peak,
            new NetworkConnectionsFrame(endpoints, NetworkAddressFamilyStatus.Success,
                NetworkAddressFamilyStatus.Success),
            peak.Processes, network);

        var text = CaptureReportText.Report(fired, Guid.NewGuid(), CaptureReportText.Snapshot(fired, [peak], 5),
            capture, 5);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("p7").And.Contain("p3"));
            Assert.That(text, Does.Not.Contain("p2\t2"), "Processes respect Top 5.");
            Assert.That(text, Does.Contain("127.0.0.1:2007").And.Not.Contain("127.0.0.1:2002"),
                "Connection groups respect their independent Top 5.");
        });
    }

    [TestCase(5)]
    [TestCase(10)]
    [TestCase(15)]
    [TestCase(20)]
    [TestCase(50)]
    [TestCase(0)]
    public void Snapshot_UsesEverySupportedTopChoiceAndKeepsAnOutOfLimitTrigger(int topCount)
    {
        var processes = Enumerable.Range(1, 60).Select(index => new ProcessUsage(index, index, $"p{index}", index))
            .ToArray();
        var peak = new MonitorSample(Fired, 90, processes, 0);
        var trigger = processes[0];
        var fired = new CaptureFired(new CaptureRuleSetting(CaptureMetric.Process, true, 80, 1), peak, peak, 90,
            [90], trigger);

        var report = CaptureReportText.Snapshot(fired, [peak], topCount);

        Assert.Multiple(() =>
        {
            Assert.That(report.Processes[0].Identity, Is.EqualTo(trigger.Identity));
            Assert.That(report.Processes, Has.Count.EqualTo(topCount == 0 ? 60 : topCount + 1),
                "The trigger remains visible even when it ranks outside Top.");
            Assert.That(report.Processes.Select(process => process.Identity).Distinct().Count(),
                Is.EqualTo(report.Processes.Count));
        });
    }

    [TestCase(5)]
    [TestCase(10)]
    [TestCase(15)]
    [TestCase(20)]
    [TestCase(50)]
    [TestCase(0)]
    public void ConnectionReport_CountsGroupsIndependentlyOfEndpointRows(int top)
    {
        var owners = Enumerable.Range(1, 60).Select(id => new ProcessUsage(id, id, $"p{id}", id)).ToArray();
        var endpoints = owners.SelectMany(owner => new[]
        {
            new NetworkConnection(owner.ProcessId, owner.CreationTicks, TransportProtocol.Udp,
                new(IPAddress.Loopback, 10000 + owner.ProcessId)),
            new NetworkConnection(owner.ProcessId, owner.CreationTicks, TransportProtocol.Udp,
                new(IPAddress.Loopback, 20000 + owner.ProcessId))
        }).ToArray();
        var sample = new MonitorSample(Fired, 90, owners, 0);
        var capture = new ConnectionCapture(sample,
            new NetworkConnectionsFrame(endpoints, NetworkAddressFamilyStatus.Success,
                NetworkAddressFamilyStatus.Success),
            owners, null);
        var included = top == 0 ? 60 : top;

        var report = CaptureReportText.ConnectionLeaders(capture, top);

        Assert.That(report, Does.Contain(Strings.Format(Strings.CaptureReportConnectionCount,
            top == 0 ? Strings.AllEntries : top.ToString(CultureInfo.CurrentCulture), included, 60, 60 - included,
            included * 2)));

        var pins = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ConnectionQuery.OwnerKey(owners[0]) };
        var withPins = CaptureReportText.ConnectionLeaders(capture, top, pinnedKeys: pins);
        var withPinCount = top == 0 ? 60 : top + 1;
        Assert.That(withPins, Does.Contain(Strings.Format(Strings.CaptureReportConnectionCount,
            top == 0 ? Strings.AllEntries : top.ToString(CultureInfo.CurrentCulture), withPinCount, 60,
            60 - withPinCount, withPinCount * 2)));
        var pinnedOnly = CaptureReportText.ConnectionLeaders(capture, top, pinnedKeys: pins, pinnedOnly: true);
        Assert.That(pinnedOnly, Does.Contain(Strings.Format(Strings.CaptureReportConnectionCount,
            top == 0 ? Strings.AllEntries : top.ToString(CultureInfo.CurrentCulture), 1, 1, 0, 2)));
    }

    [Test]
    public void ConnectionReport_KeepsUnknownFlowAndWarnsAboutEndpointCoverage()
    {
        var sample = new MonitorSample(Fired, 90, [], 0);
        var network = new ProcessNetworkFrame(100, 10, ProcessNetworkQuality.Provisional, [])
        {
            FlowTrafficSupported = true,
            FlowQuality = ProcessNetworkQuality.Provisional | ProcessNetworkQuality.CapacityExceeded,
            Flows = [new(42, 100, TransportProtocol.Udp, "127.0.0.1:4000", "127.0.0.1:5000", 123, 456, 10, 20)]
        };

        var report = CaptureReportText.ConnectionLeaders(new ConnectionCapture(sample, null, [], network), 5);

        Assert.Multiple(() =>
        {
            Assert.That(report, Does.Contain("127.0.0.1:5000"));
            Assert.That(report, Does.Contain(Strings.Format(Strings.PID, 42)).And.Not.Contain("lifetime:"));
            Assert.That(report, Does.Contain(Strings.CaptureFlowIncomplete));
            Assert.That(report, Does.Contain(Strings.CaptureObservedFlowMissingEndpoint));
        });
    }

    [Test]
    public void Preferences_MissingOrInvalidRulesFallBackToDefaults()
    {
        var normalized = new AutoCapturePreferences
        {
            Rules = [new CaptureRuleSetting(CaptureMetric.Gpu, true, 400, 0)], CooldownMinutes = 0, Folder = "  "
        }.Normalized();

        Assert.Multiple(() =>
        {
            Assert.That(normalized.AllRules.Select(r => r.Metric), Is.EqualTo(Enum.GetValues<CaptureMetric>()));
            Assert.That(normalized.Rules.Single(r => r.Metric == CaptureMetric.Gpu),
                Is.EqualTo(new CaptureRuleSetting(CaptureMetric.Gpu, true, 100, 1)));
            Assert.That(normalized.CooldownMinutes, Is.EqualTo(1));
            Assert.That(normalized.Folder, Is.Null);
            Assert.That(new MonitorPreferences().AutoCapture.Enabled, Is.False, "Off unless turned on.");
        });
    }

    private string Save(string name, string text, FileAttributes attributes = FileAttributes.Normal)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        File.SetAttributes(path, attributes);
        return path;
    }

    private static string Report()
    {
        return CaptureReports.FirstLine(Guid.NewGuid()) + "\nAutomatic capture: CPU above 90% for 10 s\n";
    }

    private static MonitorSample Sample(int second, double cpu, double disk)
    {
        return new MonitorSample(Fired.AddSeconds(second), cpu,
        [
            new ProcessUsage(1, 1, "busy", 30, 100_000_000, 9_000_000),
            new ProcessUsage(2, 2, "quiet", 1, 50_000_000, 0)
        ], 0, false, Stopwatch.Frequency * (second + 1))
        {
            Resources = new ResourceSample { DiskName = "C:", DiskActivePercent = disk }
        };
    }
}
