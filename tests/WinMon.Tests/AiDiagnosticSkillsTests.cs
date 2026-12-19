using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Monitoring;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiDiagnosticSkillsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 18, 0, 45, TimeSpan.Zero);

    [TestCase("""{"scope":"history","history_interval":true,"metric":"paging"}""",
        (int)AiDataSources.History, (int)AiSkillMetric.Paging, null, true)]
    [TestCase("""{"scope":"network_traffic","metric":"network_total","application":"OneDrive"}""",
        (int)AiDataSources.NetworkTraffic, (int)AiSkillMetric.NetworkTotal, "OneDrive", false)]
    [TestCase("""{"scope":"service_usage","application":"wuauserv"}""",
        (int)AiDataSources.ServiceUsage, (int)AiSkillMetric.Cpu, "wuauserv", false)]
    [TestCase("""{"scope":"startup_apps"}""",
        (int)AiDataSources.StartupApps, (int)AiSkillMetric.Cpu, null, false)]
    public void ModelToolReadsTheNewQueries(string json, int scope, int metric, string? application, bool interval)
    {
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new { type = "tool_use", id = "case_1", name = "read_winmon_data",
                input = JsonSerializer.Deserialize<JsonElement>(json) }
        }));
        var source = (AiDataSources)scope;
        var tool = new AiDataTool(source);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        Assert.That(tool.Complete().Single().Request,
            Is.EqualTo(new AiSkillRequest(source, (AiSkillMetric)metric, Application: application, HistoryInterval: interval)));
    }

    [Test]
    public void ASharedRollingWindowKeepsBothRequestedPeakMetrics()
    {
        const string question = "Show CPU and GPU peaks over the last two hours";
        var requests = AiDataIntent.IdentifyRequests(question);
        Assert.That(requests.Select(request => request.Metric), Is.EqualTo(new[] { AiSkillMetric.Cpu, AiSkillMetric.Gpu }));
        Assert.That(requests.All(request => request.Sources == AiDataSources.History && request.HistoryMinutes == 120),
            Is.True);
    }

    [Test]
    public async Task ExplicitWindowUsesRecordedLatencyAndPagingWithExclusiveEnd()
    {
        const string question = "Compare disk latency and paging from 14:00 to 14:30 yesterday";
        var zone = TimeZoneInfo.CreateCustomTimeZone("Fixture", TimeSpan.FromHours(-6), "Fixture", "Fixture");
        var start = new DateTimeOffset(2026, 12, 18, 14, 0, 0, zone.BaseUtcOffset);
        var end = start.AddMinutes(30);
        var requests = AiDataIntent.IdentifyRequests(question);
        Assert.That(requests.Select(request => request.Metric), Is.EqualTo(new[] { AiSkillMetric.DiskLatency, AiSkillMetric.Paging }));
        var archive = new ResourceTrendArchive();
        archive.Add(Sample(start.AddMinutes(5)) with
        {
            Resources = new() { DiskName = "C:", DiskResponseSeconds = .125, PagingReadsPerSecond = 140 }
        });
        var tooLate = Sample(end) with
        {
            Resources = new() { DiskName = "C:", DiskResponseSeconds = .900, PagingReadsPerSecond = 990 }
        };
        foreach (var request in requests)
        {
            var range = AiQuestionRange.Resolve(request, question, Now, zone);
            Assert.That(range?.HistoryStart, Is.EqualTo(start));
            Assert.That(range?.HistoryEnd, Is.EqualTo(end));
            var result = await AiHistorySkill.CaptureAsync(null, Now, zone, [tooLate], archive,
                peakMetric: request.Metric, intervalStart: range?.HistoryStart, intervalEnd: range?.HistoryEnd);
            Assert.That(result.Context, Does.Contain(request.Metric == AiSkillMetric.DiskLatency ? "125" : "140")
                .And.Not.Contain("900").And.Not.Contain("990"));
        }
    }

    [Test]
    public void SavedIncidentReportsComparisonAndBoundedEvidenceWithoutRawFields()
    {
        var before = Sample(Now.AddSeconds(-10), cpu: 12);
        var during = Sample(Now, cpu: 81);
        var after = Sample(Now.AddSeconds(10), cpu: 18);
        var comparison = IncidentTimeline.Compare([before, during, after], during, CaptureMetric.Cpu);
        var evidence = new AiSavedIncidentEvidence(comparison,
            new([new(Now, "NearEvent", 1000, IncidentEventLevel.Error, "private message", 12345),
                new(Now.AddMinutes(-1), "OutsideEvent", 1001, IncidentEventLevel.Error, "")],
                [new("Application", IncidentEventCoverageStatus.Complete)], false),
            new("C:", IncidentDiskTraceStatus.Shortened, Now, Now.AddSeconds(3), 2, 2048, 1,
                0, false, [new(12345, 1, "TraceWriter", 1, 512, 512)]));
        var snapshot = AiSlowdown.Capture(new(Now, [before, during, after], CaptureMetric.Cpu, evidence));
        Assert.That(snapshot, Does.Contain(Strings.FlightRecorderBefore).And.Contain(Strings.FlightRecorderAfter)
            .And.Contain("NearEvent").And.Contain(Strings.FlightRecorderEventComplete).And.Contain("TraceWriter")
            .And.Contain(Strings.DiskTracePartial).And.Not.Contain("OutsideEvent").And.Not.Contain("private message")
            .And.Not.Contain("12345"));
        var gap = during with { IsGap = true };
        Assert.That(AiSlowdown.Capture(new(Now, [gap], CaptureMetric.Cpu, evidence)),
            Does.Contain(Strings.AiHistoryNoReadings).And.Contain("NearEvent"));
    }

    [Test]
    public void StartupReadoutReportsCoverageAndUsesPathsOnlyForLocalMatching()
    {
        var request = AiDataIntent.Identify("What starts at sign-in?");
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.StartupApps));
        StartupEntry enabled = new("Editor", StartupSource.UserRun, @"""C:\private\Editor.exe"" --secret", "private location",
            State: StartupState.Enabled);
        var observed = new AppUsage("id", "Editor", enabled.Command, "", "", 40_000_000, 3000, null, 0, 0, true, null);
        observed = observed with { ImagePath = @"C:\private\Editor.exe" };
        var inventory = new StartupInventoryResult(
            [enabled, new("UnknownApp", StartupSource.UserFolder, @"C:\private\other.exe", "", State: StartupState.Unknown)], false);
        var snapshot = AiStartupApps.Format(inventory, new(Now.AddMinutes(-2), Now, [observed]), Now);
        Assert.That(snapshot, Does.Contain(Strings.StartupInventoryPartial).And.Contain("Editor")
            .And.Contain(Strings.Format(Strings.StartupLoadFormat, 4, .003)).And.Contain("UnknownApp")
            .And.Contain(AiSkillData.Timestamp(Now.AddMinutes(-2))).And.Not.Contain("private").And.Not.Contain("secret"));
    }

    [Test]
    public void UnrecognizedUsagePeriodCannotReadSessionTotals()
    {
        const string question = "Which apps used the most CPU last month?";
        var request = AiDataIntent.Identify(question);
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.AppUsage));
        Assert.That(AiQuestionRange.Resolve(request, question, Now, TimeZoneInfo.Utc), Is.Null);
    }

    [Test]
    public void SharedVerbRoutesBothTheLiveAndHealthQuestions()
    {
        var requests = AiDataIntent.IdentifyRequests("Show current readings alongside disk latency");
        Assert.That(requests.Select(request => request.Sources),
            Is.EqualTo(new[] { AiDataSources.LivePerformance, AiDataSources.SystemHealth }));
    }

    [Test]
    public void ConfirmingAQuestionOnlyReusesAnEligiblePriorTurn()
    {
        const string port = "Who owns TCP port 42?";
        AiMessage[] prior = [new("user", port), new("assistant", "I can look that up.")];

        Assert.That(AiDataIntent.ConfirmedUsageQuestion("proceed", prior), Is.EqualTo(port));
        Assert.That(AiDataIntent.ConfirmedUsageQuestion("proceed", [prior[0], prior[1] with { WinMonData = "snapshot" }]),
            Is.Null);
        Assert.That(AiDataIntent.ConfirmedUsageQuestion("proceed", [new("user", "What happened yesterday?"), prior[1]]),
            Is.Null);
        Assert.That(AiDataIntent.ConfirmedUsageQuestion("thanks", prior), Is.Null);
    }

    [TestCase("How much CPU did editor.exe use today?")]
    [TestCase("Show app usage for editor.exe today")]
    public void NamedUsageSelectsAnAppBelowTheNormalRanking(string question)
    {
        var request = AiDataIntent.Identify(question);
        Assert.That(request, Is.EqualTo(new AiSkillRequest(AiDataSources.AppUsage,
            Period: AiUsagePeriod.Today, Application: "editor.exe")));
        Assert.That(AiQuestionRange.Resolve(request, question, Now, TimeZoneInfo.Utc), Is.Not.Null);
        var workers = Enumerable.Range(1, 6).Select(index => new ProcessUsage(index, 1, $"Worker {index}", 70));
        var archive = new UsageArchive(TimeZoneInfo.Utc);
        archive.Add(Sample(Now, processes:
            [.. workers, new ProcessUsage(7, 1, "editor", 3) { ImagePath = @"C:\private\editor.exe" }]));

        var snapshot = AiSkillData.AppUsage(new(Now), null, archive, Now, request.Metric, request.Period, request.Application);
        Assert.That(snapshot, Does.Contain("editor").And.Contain("UTC").And.Not.Contain("Worker").And.Not.Contain("private"));
    }

    [Test]
    public void ProbeSummaryCombinesCompleteMinutesAndExactRecentReadingsWithoutCountingEitherTwice()
    {
        var archived = Sample(Now.AddMinutes(-1), probe: new("router.internal", NetworkProbeOutcome.Reply, 12));
        var recent = Sample(Now.AddSeconds(-5), probe: new("router.internal", NetworkProbeOutcome.Timeout, null));
        var outside = Sample(Now.AddMinutes(-2), probe: new("outside.internal", NetworkProbeOutcome.Reply, 1));
        var archive = new ResourceTrendArchive();
        foreach (var sample in new[] { outside, archived, recent }) archive.Add(sample);

        var snapshot = AiNetworkReliability.Capture(archive, [outside, archived, recent],
            Now.AddSeconds(-105), Now);
        Assert.That(snapshot, Does.Contain(Strings.Format(Strings.AiProbeSummary, 1, 1, 1, 0, "12.0", "12"))
            .And.Not.Contain("router.internal").And.Not.Contain("outside.internal"));
    }

    [Test]
    public void ReliabilityUsesTheRequestedLocalWindow()
    {
        const string question = "Was my connection dropping yesterday from 16:00 to 16:30?";
        var request = AiDataIntent.Identify(question);
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.NetworkReliability));
        var range = AiQuestionRange.Resolve(request, question, Now, TimeZoneInfo.Utc);
        Assert.That(range?.ProbeStart, Is.EqualTo(new DateTimeOffset(2026, 12, 18, 16, 0, 0, TimeSpan.Zero)));
        Assert.That(range?.ProbeEnd, Is.EqualTo(new DateTimeOffset(2026, 12, 18, 16, 30, 0, TimeSpan.Zero)));
    }

    [Test]
    public void SlowdownUsesAnObservedLocalTimeAndRejectsAFutureTime()
    {
        const string earlier = "Why was my computer slow at 17:55 today?";
        const string later = "Why was my computer slow at 18:55 today?";
        var request = AiDataIntent.Identify(earlier);
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.Slowdown));
        Assert.That(AiQuestionRange.Resolve(request, earlier, Now, TimeZoneInfo.Utc)?.SlowdownTime,
            Is.EqualTo(new DateTimeOffset(2026, 12, 19, 17, 55, 0, TimeSpan.Zero)));
        Assert.That(AiQuestionRange.Resolve(request, later, Now, TimeZoneInfo.Utc), Is.Null);
    }

    [Test]
    public void SlowdownReportsRepeatedPressureAndAvailableProcessEvidence()
    {
        var before = Sample(Now.AddSeconds(-2), cpu: 90, processes:
            [new ProcessUsage(1, 1, "Busy editor", 80) { ImagePath = @"C:\private\editor.exe" }]);
        var peak = before with
        {
            Timestamp = Now.AddSeconds(-1), TotalCpuPercent = 96,
            Processes = [new ProcessUsage(2, 1, "Later process", 86)]
        };
        var snapshot = AiSlowdown.Capture([before, peak], Now.AddSeconds(-5), Now, before.Timestamp, CaptureMetric.Cpu);
        Assert.That(snapshot, Does.Contain(Strings.Format(Strings.AiSlowdownElevated, 2, 2, "85.0 %"))
            .And.Contain("Busy editor").And.Contain("Later process").And.Contain(Strings.DetailPagingReads)
            .And.Not.Contain("private"));
    }

    [Test]
    public void SlowdownKeepsResourceOnlyReadingsWithoutAttributingThemToProcesses()
    {
        var selected = Sample(Now, cpu: 99, processes: [new ProcessUsage(1, 1, "Unavailable contributor", 90)]) with
        {
            ResourceOnly = true
        };
        var gap = selected with { Timestamp = Now.AddSeconds(-1), IsGap = true };

        var snapshot = AiSlowdown.Capture([gap, selected], gap.Timestamp, Now, selected.Timestamp, CaptureMetric.Cpu);

        Assert.That(snapshot, Does.Contain(Strings.Format(Strings.AiSlowdownElevated, 1, 1, "85.0 %"))
            .And.Contain(Strings.Format(Strings.AiSlowdownSelectedTime, AiSkillData.Timestamp(Now)))
            .And.Not.Contain("Unavailable contributor"));
        Assert.That(AiSlowdown.Capture([gap], gap.Timestamp, Now), Is.Null);
    }

    [Test]
    public void ServiceUsageRanksMeasuredHostsAndKeepsSharedServicesTogether()
    {
        var sharedHost = new ProcessUsage(41, 1, "Shared host", 8) { PrivateBytes = 4096 };
        var dedicatedHost = new ProcessUsage(42, 1, "Dedicated host", 80) { PrivateBytes = 1024 };
        var services = Enumerable.Range(1, 9)
            .Select(index => new ServiceObservation($"shared{index}", $"Shared {index}", 4, 41, 0)).ToArray();
        var dedicated = new ServiceObservation("dedicated", "", 4, 42, 0);
        var frame = new ServiceFrame(Sample(Now),
        [
            new("dedicated", [dedicated], dedicatedHost, [dedicatedHost]),
            new("shared", services, sharedHost, [sharedHost])
        ]);

        var snapshot = AiServiceUsage.Capture(frame, Now, viewPaused: true, AiSkillMetric.Memory);

        var rows = snapshot?.Split('\n').TakeLast(2).ToArray();
        Assert.That(rows, Is.Not.Null);
        Assert.That(rows![0], Does.Contain(Strings.Format(Strings.SharedServiceHost, sharedHost.Name, 41))
            .And.Contain("Shared 8 …").And.Not.Contain("Shared 9"));
        Assert.That(rows[1], Does.Contain(Strings.ServiceDedicatedHost).And.Contain(dedicated.Name));
        Assert.That(AiServiceUsage.Capture(frame, Now.AddSeconds(5), false, AiSkillMetric.Memory), Is.Null);

        var request = AiDataIntent.Identify("How busy is the shared9 Windows service?");
        Assert.That(request, Is.EqualTo(new AiSkillRequest(AiDataSources.ServiceUsage, Application: "shared9")));
        var named = AiServiceUsage.Capture(frame, Now, false, AiSkillMetric.Memory, request.Application);
        Assert.That(named, Does.Contain("Shared 9 (shared9)")
            .And.Contain(Strings.Format(Strings.SharedServiceHost, sharedHost.Name, 41))
            .And.Not.Contain(dedicatedHost.Name));

        var host = AiServiceUsage.Capture(frame, Now, true, AiSkillMetric.Cpu, serviceHostPid: 41);
        Assert.That(host, Does.Contain(Strings.Format(Strings.SharedServiceHost, sharedHost.Name, 41))
            .And.Contain(Strings.AiReadingsWhilePaused).And.Not.Contain(dedicated.Name));
    }

    private static MonitorSample Sample(DateTimeOffset at, double cpu = 80, ProcessUsage[]? processes = null,
        NetworkProbeReading? probe = null) =>
        new(at, cpu, processes ?? [], 0)
        {
            IntervalSeconds = 1, IntervalCpuTicks = TimeSpan.TicksPerSecond * 10,
            Resources = new() { NetworkProbe = probe, PagingReadsPerSecond = 4, CommittedBytes = 95, CommitLimitBytes = 100 }
        };
}
