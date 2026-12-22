using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.TestFixtures;

namespace WinMon.Mcp.Tests;

[TestFixture]
public sealed class CapabilityParityTests
{
    [Test]
    public async Task SharedParityFixtureRetainsIdenticalEventAndProbeEvidence()
    {
        using var folder = new TestFolder();
        var file = Path.Combine(folder.Path, "resource-trends.json.gz");
        await ResourceTrendArchive.SaveAsync(file, AiMcpParityFixture.Probes().Snapshot());
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, readSystemEvents: (_, _, _) => AiMcpParityFixture.Events);
        var start = AiMcpParityFixture.Start;
        var end = AiMcpParityFixture.End;
        var events = (await tools.GetSystemEvents(start, end)).StructuredContent!.Value;
        var row = events.GetProperty("data").GetProperty("categories")[0];
        Assert.That(row.GetProperty("count").GetInt32(), Is.EqualTo(2));
        Assert.That(row.GetProperty("latestUtc").GetDateTimeOffset(), Is.EqualTo(start.AddMinutes(1)));
        Assert.That(events.GetProperty("status").GetString(), Is.EqualTo("ok"));
        Assert.That(events.GetRawText(), Does.Not.Contain("private evidence"));
        var probes = (await tools.GetNetworkReliability(start, end, file)).StructuredContent!.Value;
        var data = probes.GetProperty("data");
        var target = data.GetProperty("targets")[0];
        Assert.That(data.GetProperty("observedMinutes").GetInt32(), Is.EqualTo(3));
        Assert.That(target.GetProperty("replies").GetInt32(), Is.EqualTo(2));
        Assert.That(target.GetProperty("timeouts").GetInt32(), Is.EqualTo(1));
        Assert.That(target.GetProperty("unavailable").GetInt32(), Is.Zero);
        Assert.That(target.GetProperty("averageRoundTripMilliseconds").GetDouble(), Is.EqualTo(30));
        Assert.That(target.GetProperty("peakRoundTripMilliseconds").GetDouble(), Is.EqualTo(40));
        Assert.That(probes.GetRawText(), Does.Not.Contain("private.example"));
    }

    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void SnapshotIncludesMemoryPressureAndGpuAllocationWithoutInventingMissingValues()
    {
        var metrics = SystemMetrics.From(new MonitorSample(Start, 12, [], 0)
        {
            Resources = new ResourceSample
            {
                AvailableMemoryBytes = 400, CommittedBytes = 600, CommitLimitBytes = 800,
                PagingReadsPerSecond = 3, GpuMemoryUsedBytes = 100, GpuMemoryTotalBytes = 200,
                DiskName = "C:", DiskActivePercent = 4, DiskReadBytesPerSecond = 10,
                DiskWriteBytesPerSecond = 20, SecondaryDiskName = "D:", SecondaryDiskActivePercent = 0,
                SecondaryDiskReadBytesPerSecond = null, SecondaryDiskWriteBytesPerSecond = 30
            }
        });
        Assert.Multiple(() =>
        {
            Assert.That(metrics.AvailableMemoryBytes, Is.EqualTo(400));
            Assert.That(metrics.CommitUtilizationPercent, Is.EqualTo(75));
            Assert.That(metrics.PagingReadsPerSecond, Is.EqualTo(3));
            Assert.That(metrics.GpuMemoryUsedBytes, Is.EqualTo(100));
            Assert.That(metrics.GpuSharedMemoryUsedBytes, Is.Null);
            Assert.That(metrics.MetricAvailability["gpuSharedMemoryUsedBytes"], Is.False);
            Assert.That(metrics.Disks.Select(disk => disk.Name), Is.EqualTo(new[] { "C:", "D:" }));
            Assert.That(metrics.Disks[0].CombinedBytesPerSecond, Is.EqualTo(30));
            Assert.That(metrics.Disks[1].ActivePercent, Is.Zero);
            Assert.That(metrics.Disks[1].ReadBytesPerSecond, Is.Null);
        });
    }

    [Test]
    public void ParentIdentityMustPrecedeChildStartAndMatchClockDomain()
    {
        var child = new ProcessUsage(2, 20, "child", 0) { ParentProcessId = 1, StartedAtUtc = Start };
        var parent = new ProcessUsage(1, 10, "parent", 0);
        Assert.Multiple(() =>
        {
            Assert.That(ProcessMetrics.From(child, [parent]).ParentName, Is.EqualTo("parent"));
            Assert.That(ProcessMetrics.From(child, [parent with { CreationTicks = 30 }]).ParentIdentity, Is.Null);
            Assert.That(ProcessMetrics.From(child, []).ParentPid, Is.EqualTo(1));
            Assert.That(ProcessMetrics.From(child).StartedAtUtc, Is.EqualTo(Start));
        });
    }

    [Test]
    public void StartTimeComesFromTheWindowsFileTimeTokenOnly()
    {
        var process = new ProcessUsage(1, Start.ToFileTime(), "app", 0);
        Assert.Multiple(() =>
        {
            Assert.That(ProcessMetrics.From(process).StartedAtUtc, Is.EqualTo(Start));
            Assert.That(ProcessMetrics.From(process with { CreationTicks = 0 }).StartedAtUtc, Is.Null);
            Assert.That(ProcessMetrics.From(process with { CreationTicks = long.MaxValue }).StartedAtUtc, Is.Null);
            Assert.That(ProcessMetrics.From(process with
            {
                LifetimeDomain = Enum.GetValues<ProcessLifetimeDomain>()
                    .First(domain => domain != ProcessLifetimeDomain.WindowsFileTime)
            }).StartedAtUtc, Is.Null, "Other domains have opaque units.");
        });
    }

    [Test]
    public async Task SystemEventsUsesSharedClassificationAndDoesNotExposeMessages()
    {
        IncidentEvent[] events =
        [
            new(Start, "Microsoft-Windows-Kernel-Power", 41, IncidentEventLevel.Error, "private text"),
            new(Start.AddMinutes(1), "EventLog", 6008, IncidentEventLevel.Warning, "private text"),
            new(Start, "Ntfs", 98, IncidentEventLevel.Information, "healthy"),
            new(Start, "Microsoft-Windows-Time-Service", 129, IncidentEventLevel.Warning, "no domain peer"),
            new(Start.AddHours(1), "disk", 7, IncidentEventLevel.Error, "outside window")
        ];
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, readSystemEvents: (_, _, _) => new(events,
            [new("System", IncidentEventCoverageStatus.Complete)], false));
        var result = await tools.GetSystemEvents(Start, Start.AddHours(1));
        var json = result.StructuredContent!.Value;
        var rows = json.GetProperty("data").GetProperty("categories");
        Assert.Multiple(() =>
        {
            Assert.That(json.GetProperty("status").GetString(), Is.EqualTo("ok"));
            Assert.That(rows.GetArrayLength(), Is.EqualTo(1));
            Assert.That(rows[0].GetProperty("category").GetString(), Is.EqualTo("UnexpectedShutdown"));
            Assert.That(rows[0].GetProperty("count").GetInt32(), Is.EqualTo(2));
            Assert.That(json.GetRawText(), Does.Not.Contain("private text"));
            Assert.That(SystemEventSummary.Count(new(events, [], false), Start, Start.AddHours(1))[0].Count, Is.EqualTo(2));
        });
    }

    [TestCase(IncidentEventCoverageStatus.Unknown, "partial")]
    [TestCase(IncidentEventCoverageStatus.Unreadable, "unavailable")]
    public async Task SystemEventsWithNoMatchesReportCoverageLikeAskAi(IncidentEventCoverageStatus coverage,
        string expected)
    {
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, readSystemEvents: (_, _, _) => new([],
            [new("System", coverage)], false));
        var json = (await tools.GetSystemEvents(Start, Start.AddHours(1))).StructuredContent!.Value;
        Assert.That(json.GetProperty("status").GetString(), Is.EqualTo(expected));
    }

    [Test]
    public async Task ArchiveQueriesPreferDesktopOverlapAndFillMissingMetricsAndProbeMinutes()
    {
        using var folder = new TestFolder();
        var desktop = Path.Combine(folder.Path, "desktop");
        var background = Path.Combine(folder.Path, "background");
        var d = new ResourceTrendArchive();
        var b = new ResourceTrendArchive();
        d.Add(Sample(Start.AddSeconds(5), 10, null, new("private.example", NetworkProbeOutcome.Reply, 20)));
        b.Add(Sample(Start.AddSeconds(5), 90, 70, null));
        b.Add(Sample(Start.AddMinutes(1).AddSeconds(5), 30, 60,
            new("private.example", NetworkProbeOutcome.Timeout, null)));
        var explicitFile = System.IO.Path.Combine(desktop, "resource-trends.json.gz");
        await ResourceTrendArchive.SaveAsync(explicitFile, d.Snapshot());
        await ResourceTrendArchive.SaveAsync(Path.Combine(background, "resource-trends.json.gz"), b.Snapshot());
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, diagnosisDataDirectory: desktop, backgroundDataDirectory: background);
        var cpu = (await tools.GetResourceTrends("Cpu", 1, Start.AddHours(1))).StructuredContent!.Value.GetProperty("data");
        var single = (await tools.GetResourceTrends("Cpu", 1, Start.AddHours(1), filePath: explicitFile))
            .StructuredContent!.Value.GetProperty("data");
        var probes = (await tools.GetNetworkReliability(Start, Start.AddHours(1))).StructuredContent!.Value;
        Assert.Multiple(() =>
        {
            Assert.That(cpu.GetProperty("observedSeconds").GetDouble(), Is.EqualTo(10));
            Assert.That(cpu.GetProperty("weightedAverage").GetDouble(), Is.EqualTo(20));
            Assert.That(single.GetProperty("observedSeconds").GetDouble(), Is.EqualTo(5));
            Assert.That(cpu.GetProperty("sources").GetArrayLength(), Is.EqualTo(2));
            Assert.That(probes.GetProperty("data").GetProperty("observedMinutes").GetInt32(), Is.EqualTo(2));
            Assert.That(probes.GetProperty("data").GetProperty("targets")[0].GetProperty("timeouts").GetInt32(), Is.EqualTo(1));
            Assert.That(probes.GetRawText(), Does.Not.Contain("private.example"));
        });
    }

    [Test]
    public async Task RollingUsageReturnsCoverageAndDoesNotExposeGroupingKeys()
    {
        using var folder = new TestFolder();
        var path = Path.Combine(folder.Path, "usage-rolling.json.gz");
        await RollingUsageArchive.SaveAsync(path, new(1, Start.AddMinutes(1),
            [new(Start, 30, false, [new("private-key", "Editor", "Editor", 100, 20, null)])]));
        await using var owner = OfflineOwner();
        var reply = (await new DiagnosticTools(owner.Runtime).GetRollingUsage(12, filePath: path)).StructuredContent!.Value;
        Assert.Multiple(() =>
        {
            Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("partial"));
            Assert.That(reply.GetProperty("data").GetProperty("observedSeconds").GetDouble(), Is.EqualTo(30));
            Assert.That(reply.GetProperty("data").GetProperty("apps")[0].GetProperty("cpuTicks").GetInt64(), Is.EqualTo(100));
            Assert.That(reply.GetRawText(), Does.Not.Contain("private-key"));
        });
    }

    [Test]
    public async Task CorruptRollingUsageArchiveIsUnavailable()
    {
        using var folder = new TestFolder();
        var path = Path.Combine(folder.Path, "usage-rolling.json.gz");
        await File.WriteAllBytesAsync(path, [1, 2, 3, 4]);
        await using var owner = OfflineOwner();
        var reply = (await new DiagnosticTools(owner.Runtime).GetRollingUsage(12, filePath: path)).StructuredContent!.Value;
        Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("unavailable"));
    }

    [Test]
    public async Task StartupInventoryRetainsStatesAndRedactsCommandsAndLocations()
    {
        await using var owner = OfflineOwner();
        var tools = new DiagnosticTools(owner.Runtime, readStartupInventory: () => new(
            [new("Editor", WindowsStartupSource.UserRun, "private-command", "private-location", WindowsStartupState.Enabled),
             new(@"C:\private.exe", WindowsStartupSource.UserFolder, "secret", "private-location", WindowsStartupState.Unknown)], false));
        var reply = (await tools.GetStartupApps()).StructuredContent!.Value;
        Assert.Multiple(() =>
        {
            Assert.That(reply.GetProperty("status").GetString(), Is.EqualTo("partial"));
            Assert.That(reply.GetProperty("data").GetProperty("enabled").GetInt32(), Is.EqualTo(1));
            Assert.That(reply.GetProperty("data").GetProperty("unknown").GetInt32(), Is.EqualTo(1));
            Assert.That(reply.GetRawText(), Does.Not.Contain("private").And.Not.Contain("secret"));
        });
    }

    [Test]
    public async Task CaptureRulesReadsOnlySanitizedConfiguration()
    {
        using var folder = new TestFolder();
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "settings.json"), """
            {"AutoCapture":{"Enabled":true,"CooldownMinutes":7,"Folder":"private-folder","Rules":[
            {"Metric":"Cpu","Enabled":true,"Threshold":95,"Seconds":5},
            {"Metric":"NetworkProbeLatency","Enabled":true,"Threshold":200,"Seconds":3,"Target":"private.example","AlertOnly":true}],
            "NotResponding":{"Metric":"AppNotResponding","Enabled":true,"Threshold":1,"Seconds":4},
            "Alerts":[{"Condition":"PrimaryDiskSpace","Enabled":true,"Seconds":30,"FreeGiB":20},
            {"Condition":"ApplicationExited","Enabled":true,"Seconds":5,"Target":"C:\\private\\editor.exe"},
            {"Condition":"ServiceStopped","Enabled":false,"Seconds":5,"Target":"private-service"}]},
            "Ai":{"CredentialId":"private-credential"}}
            """);
        await using var owner = OfflineOwner();
        var result = (await new DiagnosticTools(owner.Runtime, diagnosisDataDirectory: folder.Path).GetCaptureRules()).StructuredContent!.Value;
        var data = result.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(data.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(data.GetProperty("cooldownMinutes").GetInt32(), Is.EqualTo(7));
            Assert.That(data.GetProperty("enabledRules").GetArrayLength(), Is.EqualTo(3));
            Assert.That(data.GetProperty("enabledRules")[2].GetProperty("metric").GetString(),
                Is.EqualTo("AppNotResponding"));
            Assert.That(data.GetProperty("enabledRules")[1].GetProperty("alertOnly").GetBoolean(), Is.True);
            Assert.That(data.GetProperty("enabledAlerts").GetArrayLength(), Is.EqualTo(2));
            Assert.That(data.GetProperty("enabledAlerts")[0].GetProperty("freeGiB").GetDouble(), Is.EqualTo(20));
            Assert.That(result.GetRawText(), Does.Not.Contain("private"));
        });
    }

    private static MonitorSample Sample(DateTimeOffset time, double cpu, ulong? available, NetworkProbeReading? probe) =>
        new(time, cpu, [], 0)
        {
            IntervalSeconds = 5,
            Resources = new ResourceSample { AvailableMemoryBytes = available, NetworkProbe = probe }
        };

    private static SamplingOwner OfflineOwner() => new(() => throw new AssertionException("Must not sample"),
        new StaticClock());

    private sealed class StaticClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Start.AddHours(2);
    }

    private sealed class TestFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("WinMonParity-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
