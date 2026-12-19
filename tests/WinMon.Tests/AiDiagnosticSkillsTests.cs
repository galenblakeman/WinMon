using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiDiagnosticSkillsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 18, 0, 45, TimeSpan.Zero);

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

    private static MonitorSample Sample(DateTimeOffset at, double cpu = 80, ProcessUsage[]? processes = null,
        NetworkProbeReading? probe = null) =>
        new(at, cpu, processes ?? [], 0)
        {
            IntervalSeconds = 1, IntervalCpuTicks = TimeSpan.TicksPerSecond * 10,
            Resources = new() { NetworkProbe = probe, PagingReadsPerSecond = 4, CommittedBytes = 95, CommitLimitBytes = 100 }
        };
}
