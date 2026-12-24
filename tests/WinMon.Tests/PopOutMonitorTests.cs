using System.Windows.Automation;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
public sealed class PopOutMonitorTests
{
    [Test]
    [Apartment(ApartmentState.STA)]
    public void WindowOmitsLiveStatusRowAndGpuEngineButRetainsAdapterAndInactiveStatus()
    {
        var target = PopOutTarget.ForApp("browser", "Browser", "browser.exe");
        var window = new PopOutMonitorWindow(target, false);
        try
        {
            var sample = Sample() with
            {
                Resources = new ResourceSample { GpuPercent = 5, GpuEngine = "3D", GpuName = "Test adapter" }
            };
            window.Add(new PopOutReading(sample, ProcessCount: 2));
            window.Refresh();
            Assert.Multiple(() =>
            {
                Assert.That(window.FindName("TargetStatus"), Is.Null);
                Assert.That(window.TargetDetails.Text, Is.EqualTo(PopOutTarget.JoinDetails(target.Detail,
                    Strings.Format(Strings.PopOutProcessCount, 2))));
                Assert.That(window.FindName("GpuEngineValue"), Is.Null);
                Assert.That(window.GpuAdapterValue.Text, Is.EqualTo("Test adapter"));
                Assert.That(AutomationProperties.GetName(window.Chart), Does.StartWith(Strings.PopOutChart)
                    .And.Contain(PopOutTarget.JoinDetails(Strings.GPU, TableMetricText.Percent(5))));
            });
            window.Add(new PopOutReading(Sample(), ProcessCount: 0));
            window.Refresh();
            Assert.That(window.TargetDetails.Text, Does.Contain(Strings.PopOutInactive));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void ProcessHistoryIgnoresOtherLifetimesAndOnlyLiveEvidenceCanMarkExit()
    {
        var owner = Process(14, 20, 9) with { WorkingSetBytes = 450 };
        var replacement = Process(14, 30, 80);
        var target = PopOutTarget.ForProcess(owner, false, "Browser");
        var before = PopOutReading.Observe(target, Sample(replacement), false, null, null);
        var current = PopOutReading.Observe(target, Sample(owner, Process(90, 21, 72)), true, null, null);
        var exited = PopOutReading.Observe(target, Sample(replacement) with { UnavailableProcesses = 3 },
            true, null, null);
        var gap = PopOutReading.Observe(target, Sample() with { IsGap = true }, true, null, null);
        Assert.Multiple(() =>
        {
            Assert.That(before.Exited, Is.False);
            Assert.That(before.Chart.TotalCpuPercent, Is.Null);
            Assert.That(current.Chart.TotalCpuPercent, Is.EqualTo(9));
            Assert.That(current.ResidentBytes, Is.EqualTo(450UL));
            Assert.That(exited.Exited, Is.True);
            Assert.That(exited.Chart.TotalCpuPercent, Is.Null);
            Assert.That(gap.Exited, Is.False);
        });
    }

    [Test]
    public void AppUsesMatchingExecutableMembersAndDoesNotDeriveAdapterOrDriveUtilization()
    {
        var first = Process(14, 20, 9);
        var second = Process(15, 21, 6) with { ImagePath = first.ImagePath.ToUpperInvariant() };
        var another = Process(16, 22, 72) with { ImagePath = @"C:\Other\browser.exe" };
        var target = PopOutTarget.ForProcess(first, true, "Browser");
        var network = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.Provisional,
            [new(14, 20, 0, 0, 50, 25), new(15, 21, 0, 0, 150, 75), new(16, 22, 0, 0, 900, 800)]);
        var reading = PopOutReading.Observe(target, Sample(first, second, another), true, null, network);
        var compacted = PopOutReading.Observe(target,
            Sample(first with { WorkingSetBytes = 450 }) with { CompactedProcesses = 1 }, false, null, null);
        Assert.Multiple(() =>
        {
            Assert.That(reading.ProcessCount, Is.EqualTo(2));
            Assert.That(reading.ResidentBytes, Is.Null);
            Assert.That(compacted.ResidentBytes, Is.Null);
            Assert.That(reading.Chart.TotalCpuPercent, Is.EqualTo(15));
            Assert.That(reading.Chart.Resources.MemoryPercent, Is.EqualTo(5));
            Assert.That(reading.Chart.Resources.GpuPercent, Is.EqualTo(10));
            Assert.That(reading.IoRate, Is.EqualTo(400));
            Assert.That(reading.ReadIoRate, Is.EqualTo(300));
            Assert.That(reading.WriteIoRate, Is.EqualTo(100));
            Assert.That(reading.Chart.Resources.DiskActivePercent, Is.Null);
            Assert.That(reading.Chart.Resources.ReceiveBytesPerSecond, Is.EqualTo(200));
            Assert.That(reading.Chart.Resources.SendBytesPerSecond, Is.EqualTo(100));
            Assert.That(reading.Chart.Resources.NetworkPercent, Is.Null);
        });
    }

    [Test]
    public void ServiceUsesSelectedScopeAndDropsMetricsWhenTheHostIsShared()
    {
        var host = Process(14, 20, 9) with { ThreadCount = 4, HandleCount = 145, WorkingSetBytes = 400 };
        var worker = Process(15, 21, 6) with { ThreadCount = 11, HandleCount = 308, WorkingSetBytes = 500 };
        var sample = Sample(host, worker);
        var service = new ServiceObservation("Agent", "Build Agent", 4, 14, 0);
        var group = new ServiceGroup("host", [service], host, [host, worker]);
        var frame = new ServiceFrame(sample, [group]);
        var target = new PopOutTarget(PopOutTargetKind.Service, "agent", service.DisplayName, service.Name);
        var hostOnly = PopOutReading.Observe(target, sample, true, frame, null);
        var combined = PopOutReading.Observe(target with { IncludeWorkers = true }, sample, true, frame, null);
        var shared = PopOutReading.Observe(target, sample, true,
            new ServiceFrame(sample, [group with { Services = [service, service with { Name = "Other" }] }]), null);
        Assert.Multiple(() =>
        {
            Assert.That(hostOnly.Chart.TotalCpuPercent, Is.EqualTo(9));
            Assert.That(combined.Chart.TotalCpuPercent, Is.EqualTo(15));
            Assert.That(hostOnly.ThreadCount, Is.EqualTo(4));
            Assert.That(combined.ThreadCount, Is.EqualTo(15));
            Assert.That(hostOnly.HandleCount, Is.EqualTo(145));
            Assert.That(combined.HandleCount, Is.EqualTo(453));
            Assert.That(hostOnly.ResidentBytes, Is.EqualTo(400UL));
            Assert.That(combined.ResidentBytes, Is.Null);
            Assert.That(shared.SharedHost, Is.True);
            Assert.That(shared.Service, Is.EqualTo(service));
            Assert.That(shared.ThreadCount, Is.Null);
            Assert.That(shared.HandleCount, Is.Null);
            Assert.That(shared.Chart.TotalCpuPercent, Is.Null);
            Assert.That(shared.Chart.Resources.MemoryPercent, Is.Null);
        });
    }

    [Test]
    public void AppUsesTheAdapterAndEngineOfItsWinningGpuReading()
    {
        var first = Process(14, 20, 9) with { ThreadCount = 7, HandleCount = 110, GpuPercent = 15 };
        var second = Process(15, 21, 6) with
        {
            ThreadCount = 12, HandleCount = 192, GpuPercent = 45, GpuId = "gpu1", GpuEngine = "Copy"
        };
        var sample = Sample(first, second);
        sample = sample with
        {
            Resources = sample.Resources with
            {
                GpuId = "gpu0", GpuName = "Primary adapter",
                GpuThermals = [new("gpu1", "Second adapter", null, null, null, null, null)]
            }
        };
        var target = PopOutTarget.ForProcess(first, true, "Browser");
        var app = PopOutReading.Observe(target, sample, true, null, null);
        var missingDetails = PopOutReading.Observe(target, sample with
        {
            Processes = [first, second with { ThreadCount = null, HandleCount = null }],
            Resources = sample.Resources with { GpuThermals = [] }
        }, false, null, null);
        Assert.Multiple(() =>
        {
            Assert.That(app.ThreadCount, Is.EqualTo(19));
            Assert.That(app.HandleCount, Is.EqualTo(302));
            Assert.That(app.Chart.Resources.GpuPercent, Is.EqualTo(45));
            Assert.That(app.Chart.Resources.GpuId, Is.EqualTo("gpu1"));
            Assert.That(app.Chart.Resources.GpuEngine, Is.EqualTo("Copy"));
            Assert.That(app.Chart.Resources.GpuName, Is.EqualTo("Second adapter"));
            Assert.That(missingDetails.ThreadCount, Is.Null);
            Assert.That(missingDetails.HandleCount, Is.Null);
            Assert.That(missingDetails.Chart.Resources.GpuName, Is.Empty);
            Assert.That(missingDetails.HasLiveSample, Is.False);
        });
    }

    [Test]
    public void UnavailableReadingsAreDistinctFromMeasuredZero()
    {
        var process = Process(14, 20, 0) with { GpuPercent = 0 };
        var target = PopOutTarget.ForProcess(process, false, "Browser");
        var network = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.WarmingUp, [new(14, 20, 0, 0, 0, 0)]);
        var reading = PopOutReading.Observe(target, Sample(process), true, null, network);
        var missingCpu = PopOutReading.Observe(target, Sample(process with { CpuAvailable = false }),
            true, null, network);
        Assert.Multiple(() =>
        {
            Assert.That(reading.Chart.TotalCpuPercent, Is.Zero);
            Assert.That(reading.Chart.Resources.GpuPercent, Is.Zero);
            Assert.That(reading.Chart.Resources.ReceiveBytesPerSecond, Is.Null);
            Assert.That(missingCpu.Chart.TotalCpuPercent, Is.Null);
        });
    }

    [Test]
    public void AppShowsObservedTrafficWhenSomeMembersAreMissingOrCollectionIsIncomplete()
    {
        var browser = Process(14, 20, 9);
        var missing = Process(15, 21, 0);
        var networkOwner = Process(16, 22, 5);
        var unrelated = Process(17, 23, 80) with { ImagePath = @"C:\Other\browser.exe" };
        var network = new ProcessNetworkFrame(1, 1, ProcessNetworkQuality.Incomplete,
        [
            new(14, 20, 0, 0, 150, 10), new(16, 22, 0, 0, 50, 5), new(17, 23, 0, 0, 800, 990)
        ])
        {
            Owners = [networkOwner, unrelated]
        };
        var target = PopOutTarget.ForProcess(browser, true, "Browser");
        var sample = Sample(browser, missing);
        var app = PopOutReading.Observe(target, sample, true, null, network);
        var process = PopOutReading.Observe(PopOutTarget.ForProcess(browser, false, "Browser"), sample,
            true, null, network);
        var missingProcess = PopOutReading.Observe(PopOutTarget.ForProcess(missing, false, "Browser"),
            sample, true, null, network);
        var peaks = PopOutPeaks.Find([app], 120);
        Assert.Multiple(() =>
        {
            Assert.That(app.NetworkIncomplete, Is.True);
            Assert.That(app.Chart.Resources.ReceiveBytesPerSecond, Is.EqualTo(200));
            Assert.That(app.Chart.Resources.SendBytesPerSecond, Is.EqualTo(15));
            Assert.That(peaks.Receive, Is.EqualTo(new PopOutPeak<double>(200, app.Chart.Timestamp, true)));
            Assert.That(process.Chart.Resources.ReceiveBytesPerSecond, Is.EqualTo(150));
            Assert.That(missingProcess.Chart.Resources.ReceiveBytesPerSecond, Is.Null);
        });
    }

    [Test]
    public void PeaksUseTheSelectedRangeAndDirectionsCanPeakInDifferentSamples()
    {
        var old = new PopOutReading(Sample() with
        {
            TotalCpuPercent = 90,
            Resources = new ResourceSample { GpuPercent = 50 }
        }, IoRate: 900);
        var receive = new PopOutReading(Sample() with
        {
            Timestamp = DateTimeOffset.UnixEpoch.AddSeconds(180),
            TotalCpuPercent = 16,
            Resources = new ResourceSample { UsedMemoryBytes = 300, ReceiveBytesPerSecond = 200, SendBytesPerSecond = 20 }
        }, IoRate: 6_100, ReadIoRate: 6_000, WriteIoRate: 100);
        var send = new PopOutReading(Sample() with
        {
            Timestamp = DateTimeOffset.UnixEpoch.AddSeconds(300),
            TotalCpuPercent = 16,
            Resources = new ResourceSample
            {
                UsedMemoryBytes = 180, TotalMemoryBytes = 2_000, GpuPercent = 2.2,
                ReceiveBytesPerSecond = 100, SendBytesPerSecond = 50
            }
        }, IoRate: 25_050, ReadIoRate: 50, WriteIoRate: 25_000);
        PopOutReading[] history = [old, receive, send];
        var recent = PopOutPeaks.Find(history, 120);
        var longer = PopOutPeaks.Find(history, 600);
        Assert.Multiple(() =>
        {
            Assert.That(recent.Cpu, Is.EqualTo(new PopOutPeak<double>(16, send.Chart.Timestamp)));
            Assert.That(recent.Memory, Is.EqualTo(new PopOutPeak<ulong>(300, receive.Chart.Timestamp)));
            Assert.That(recent.Io, Is.EqualTo(new PopOutPeak<double>(25_050, send.Chart.Timestamp)));
            Assert.That(recent.ReadIo, Is.EqualTo(new PopOutPeak<double>(6_000, receive.Chart.Timestamp)));
            Assert.That(recent.WriteIo, Is.EqualTo(new PopOutPeak<double>(25_000, send.Chart.Timestamp)));
            Assert.That(recent.Receive, Is.EqualTo(new PopOutPeak<double>(200, receive.Chart.Timestamp)));
            Assert.That(recent.Send, Is.EqualTo(new PopOutPeak<double>(50, send.Chart.Timestamp)));
            Assert.That(longer.Cpu, Is.EqualTo(new PopOutPeak<double>(90, old.Chart.Timestamp)));
            Assert.That(recent.VisibleMetrics, Is.EqualTo(29));
            Assert.That(recent.ChartScales, Is.EqualTo(new PopOutChartScales(17.6, 2.5, 50_000)));
            Assert.That(longer.ChartScales, Is.EqualTo(new PopOutChartScales(99, 55, 50_000)));
            Assert.That(PopOutPeaks.Find([old], 120).VisibleMetrics, Is.EqualTo(17));
        });
    }

    [Test]
    public void PeaksIgnoreGapsAndDistinguishMeasuredZeroFromUnavailable()
    {
        var sample = Sample();
        var zero = new PopOutReading(sample with
        {
            TotalCpuPercent = null,
            Resources = new ResourceSample { GpuPercent = 0 }
        });
        var gap = new PopOutReading(sample with
        {
            Timestamp = sample.Timestamp.AddSeconds(1),
            IsGap = true,
            Resources = new ResourceSample { GpuPercent = 90 }
        }, IoRate: 200);
        var peaks = PopOutPeaks.Find([zero, gap], 120);
        Assert.Multiple(() =>
        {
            Assert.That(peaks.Cpu, Is.Null);
            Assert.That(peaks.Io, Is.Null);
            Assert.That(peaks.Gpu, Is.EqualTo(new PopOutPeak<double>(0, sample.Timestamp)));
            Assert.That(peaks.VisibleMetrics, Is.EqualTo(16));
        });
    }

    private static ProcessUsage Process(int pid, long lifetime, double cpu)
    {
        return new ProcessUsage(pid, lifetime, "browser.exe", cpu, IoBytesPerSecond: 200)
        {
            PrivateBytes = 50, ImagePath = @"C:\Apps\browser.exe", GpuPercent = 5, GpuId = "gpu0", GpuEngine = "3D",
            ReadIoBytesPerSecond = 150, WriteIoBytesPerSecond = 50
        };
    }

    private static MonitorSample Sample(params ProcessUsage[] processes)
    {
        return new MonitorSample(DateTimeOffset.UnixEpoch, 95, processes, 0)
        {
            Resources = new ResourceSample
            {
                CommitLimitBytes = 2000, DiskActivePercent = 48, LinkBitsPerSecond = 1_000_000_000
            }
        };
    }
}
