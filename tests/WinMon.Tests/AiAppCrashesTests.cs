using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiAppCrashesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 18, 0, 0, TimeSpan.Zero);

    [TestCase("Do you see app crashes over the last day?", true)]
    [TestCase("Which apps have been crashing?", true)]
    [TestCase("Did any apps crash in the last 24 hours?", true)]
    [TestCase("Why do apps crash?", false)]
    public void RoutesCrashQuestionsWithoutTreatingGeneralQuestionsAsLogRequests(string question, bool crash) =>
        Assert.That(AiDataIntent.Identify(question).Sources, Is.EqualTo(crash ? AiDataSources.AppCrashes : AiDataSources.None));

    [Test]
    public async Task CountsCrashesByAppAcrossSignaturesAndKeepsOnlyShareableFields()
    {
        var context = await AiAppCrashes.ReadAsync(Now.AddHours(-24), Now, CancellationToken.None, (start, end, _) =>
        {
            Assert.That(start, Is.EqualTo(Now.AddHours(-24)));
            Assert.That(end, Is.EqualTo(Now));
            return Result(
            [
                Crash("Editor.exe", -1, "module-a.dll"),
                Crash("editor.exe", -2, "module-b.dll"),
                Crash("Player.exe", -3),
                Crash("Yesterday.exe", -25),
                Crash("Future.exe", 1),
                Crash("Hung.exe", -1) with { CrashSignature = new(CrashKind.Hang, "Hung.exe", "1.0") }
            ]);
        });
        Assert.That(context, Does.Contain(Strings.AiCrashCoverageComplete)
            .And.Contain("Editor.exe · " + Strings.Format(Strings.FlightRecorderCrashDetails, 2,
                AiSkillData.Timestamp(Now.AddHours(-1))))
            .And.Contain("Player.exe").And.Not.Contain("Yesterday.exe").And.Not.Contain("Future.exe")
            .And.Not.Contain("Hung.exe").And.Not.Contain("module-a.dll").And.Not.Contain(@"C:\private").And.Not.Contain("147852"));
    }

    [Test]
    public async Task NamedAppIncludesCrashAndHangSignaturesWithoutRawEventFields()
    {
        const string question = "Why does Editor keep crashing?";
        var request = AiDataIntent.Identify(question);
        Assert.That(request, Is.EqualTo(new AiSkillRequest(AiDataSources.AppCrashes, Application: "Editor")));
        var snapshot = await AiAppCrashes.ReadAsync(Now.AddHours(-24), Now, CancellationToken.None, (_, _, _) => Result(
        [
            Crash("Editor.exe", -3, "editor-module.dll"),
            Crash("Editor.exe", -2) with { CrashSignature = new(CrashKind.Hang, "Editor.exe", "1.1") },
            Crash("Other.exe", -1)
        ]), request.Application);
        Assert.That(snapshot, Does.Contain("editor-module.dll").And.Contain("0xC0000005").And.Contain("1.1")
            .And.Contain(Strings.FlightRecorderCrashNotResponding).And.Contain(Strings.AiCrashCoverageComplete)
            .And.Not.Contain("Other.exe").And.Not.Contain("private"));
    }

    [Test]
    public async Task CrashRange_YesterdayReadsTheLocalCalendarDay()
    {
        const string question = "Which apps crashed yesterday?";
        var zone = TimeZoneInfo.CreateCustomTimeZone("Crash fixture", TimeSpan.FromHours(-6), "Crash fixture", "Crash fixture");
        var range = AiQuestionRange.Resolve(AiDataIntent.Identify(question), question, Now, zone);
        Assert.That(range, Is.Not.Null);
        var resolved = range.GetValueOrDefault();
        var context = await AiAppCrashes.ReadAsync(resolved.CrashStart.GetValueOrDefault(),
            resolved.CrashEnd.GetValueOrDefault(), CancellationToken.None, (start, end, _) =>
            {
                Assert.That(start, Is.EqualTo(Now.AddHours(-36)));
                Assert.That(end, Is.EqualTo(Now.AddHours(-12)));
                return Result([Crash("Before.exe", -37), Crash("Yesterday.exe", -25), Crash("Today.exe", -12)]);
            });
        Assert.That(context, Does.Contain("Yesterday.exe").And.Not.Contain("Before.exe").And.Not.Contain("Today.exe"));
    }

    [Test]
    public void CrashRange_UnsupportedWeekAsksForClarification()
    {
        const string question = "Which apps crashed last week?";
        Assert.That(AiQuestionRange.Resolve(AiDataIntent.Identify(question), question, Now, TimeZoneInfo.Utc), Is.Null);
    }

    [Test]
    public async Task DistinguishesEmptyCoveredLogsFromPartialOrUnreadableLogs()
    {
        var empty = await Read(Result([]));
        var partial = await Read(Result([]) with { LimitReached = true, OldestRetainedApplicationEvent = Now.AddHours(-4) });
        var unreadable = await Read(Result([]) with { ApplicationCoverage = new("Application", IncidentEventCoverageStatus.Unreadable) });
        Assert.That(empty, Does.Contain(Strings.AiCrashNoEvents).And.Contain(Strings.AiCrashCoverageComplete));
        Assert.That(partial, Does.Contain(Strings.AiCrashNoEvents).And.Contain(Strings.AiCrashCoveragePartial)
            .And.Not.Contain(Strings.AiCrashCoverageComplete));
        Assert.That(unreadable, Is.Null);
    }

    [Test]
    public void ModelToolExposesTheFixedRangeWithoutAcceptingOtherOptions()
    {
        using var valid = JsonDocument.Parse("""{"content_block":{"type":"tool_use","id":"crashes_1","name":"read_winmon_data","input":{"scope":"app_crashes"}}}""");
        using var invalid = JsonDocument.Parse("""{"content_block":{"type":"tool_use","id":"crashes_1","name":"read_winmon_data","input":{"scope":"app_crashes","usage_period":"today"}}}""");
        var tool = new AiDataTool(AiDataSources.AppCrashes);
        tool.ObserveClaude(valid.RootElement, "content_block_start");
        Assert.That(tool.Complete().Single().Request, Is.EqualTo(new AiSkillRequest(AiDataSources.AppCrashes)));
        var bad = new AiDataTool(AiDataSources.AppCrashes);
        bad.ObserveClaude(invalid.RootElement, "content_block_start");
        Assert.Throws<AiException>(() => bad.Complete());
    }

    private static Task<string?> Read(CrashEventResult result) =>
        AiAppCrashes.ReadAsync(Now.AddHours(-24), Now, CancellationToken.None, (_, _, _) => result);

    private static CrashEventResult Result(IncidentEvent[] events) =>
        new(events, new("Application", IncidentEventCoverageStatus.Complete), false, Now.AddDays(-2));

    private static IncidentEvent Crash(string app, int hours, string module = "fault.dll") =>
        new(Now.AddHours(hours), "Application Error", 1000, IncidentEventLevel.Error, @"C:\private\raw message",
            147852, 11, new(CrashKind.Crash, app, "1.0", module, "1.0", 0xC0000005, 50));
}
