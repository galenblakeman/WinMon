using System.ComponentModel;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiAppCrashesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 18, 0, 0, TimeSpan.Zero);

    [TestCase("Do you see app crashes over the last day?", true)]
    [TestCase("Which apps have been crashing?", true)]
    [TestCase("Did any apps crash in the last 24 hours?", true)]
    [TestCase("Plot app crash history yesterday", true)]
    [TestCase("Show a chart of app crashes today", true)]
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
        Assert.That(AiDataIntent.Identify("Plot crashes for Editor.exe yesterday").Application, Is.EqualTo("Editor.exe"));
        var charts = new List<AiReplyChart>();
        var snapshot = await AiAppCrashes.ReadAsync(Now.AddHours(-24), Now, CancellationToken.None, (_, _, _) => Result(
        [
            Crash("Editor.exe", -3, "editor-module.dll"),
            Crash("Editor.exe", -2) with { CrashSignature = new(CrashKind.Hang, "Editor.exe", "1.1") },
            Crash("Other.exe", -1)
        ]), request.Application, charts.Add);
        Assert.That(snapshot, Does.Contain("editor-module.dll").And.Contain("0xC0000005").And.Contain("1.1")
            .And.Contain(Strings.FlightRecorderCrashNotResponding).And.Contain(Strings.AiCrashCoverageComplete)
            .And.Not.Contain("Other.exe").And.Not.Contain("private"));
        Assert.That(charts.Single().Points.Single(), Is.EqualTo(new AiChartPoint(1, Label: "Editor.exe")));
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
        var charts = new List<AiReplyChart>();
        var empty = await Read(Result([]), charts.Add);
        var partial = await Read(Result([]) with { LimitReached = true, OldestRetainedApplicationEvent = Now.AddHours(-4) }, charts.Add);
        var unreadable = await Read(Result([]) with { ApplicationCoverage = new("Application", IncidentEventCoverageStatus.Unreadable) }, charts.Add);
        Assert.That(empty, Does.Contain(Strings.AiCrashNoEvents).And.Contain(Strings.AiCrashCoverageComplete));
        Assert.That(partial, Does.Contain(Strings.AiCrashNoEvents).And.Contain(Strings.AiCrashCoveragePartial)
            .And.Not.Contain(Strings.AiCrashCoverageComplete));
        Assert.That(unreadable, Is.Null);
        Assert.That(charts, Is.Empty);
    }

    [Test]
    public async Task ChartShowsOnlyTheRankedAppsInTheSnapshot()
    {
        var crashes = Enumerable.Range(1, 11).Select(index => Crash($"App{index:00}.exe", -index)).ToArray();
        var charts = new List<AiReplyChart>();
        var snapshot = await Read(Result(crashes), charts.Add);
        var chart = charts.Single();
        Assert.That(chart.Points.Select(point => point.Label), Is.EqualTo(crashes.Take(10).Select(item => item.CrashSignature!.Application)));
        Assert.That(chart.Coverage, Does.Contain(Strings.Format(Strings.AiCrashBounded, 10, 11)));
        Assert.That(snapshot, Does.Not.Contain("App11.exe"));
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
        Assert.That(bad.Complete().Single().Rejection, Is.Not.Null);
    }

    private static Task<string?> Read(CrashEventResult result, Action<AiReplyChart> addChart) =>
        AiAppCrashes.ReadAsync(Now.AddHours(-24), Now, CancellationToken.None, (_, _, _) => result, addChart: addChart);

    private static CrashEventResult Result(IncidentEvent[] events) =>
        new(events, new("Application", IncidentEventCoverageStatus.Complete), false, Now.AddDays(-2));

    private static IncidentEvent Crash(string app, int hours, string module = "fault.dll") =>
        new(Now.AddHours(hours), "Application Error", 1000, IncidentEventLevel.Error, @"C:\private\raw message",
            147852, 11, new(CrashKind.Crash, app, "1.0", module, "1.0", 0xC0000005, 50));
}

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [SetCulture("en-US")]
    public void AskAiChartRanksRecordedCrashesAcrossProviders([Values] AiProvider provider)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = (window.Preferences with { Ai = ChartProvider(provider) }).WithAiDataMode(AiDataMode.Review);
        using var handler = new ChartReplyHandler(provider, provider == AiProvider.Ollama
            ? "Editor had the most recorded crashes." : "Editor had the most recorded crashes.\n[[chart:app-crashes]]");
        using var http = new HttpClient(handler);

        var pending = window.AskAi.AskAiAsync("Plot app crash history yesterday", new AiClient(http, http), _ => "fixture",
            readCrashes: (start, end, _) => new CrashEventResult(
                [
                    Crash(start, "editor.exe", "one.dll"), Crash(start.AddHours(1), "Editor.exe", "two.dll"),
                    Crash(start.AddHours(2), "Player.exe", "player.dll"), Crash(end, "Outside.exe", "outside.dll"),
                    new(start.AddHours(3), "Application Hang", 1002, IncidentEventLevel.Error, "", 5,
                        CrashSignature: new(CrashKind.Hang, "Hung.exe", "1.0"))
                ], new("Application", IncidentEventCoverageStatus.Complete), true, start.AddDays(-1)));
        if (window.Preferences.Ai.IsCloud)
        {
            var reviewReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void ReviewChanged(object? sender, EventArgs args)
            {
                if (panel.ReadingPreview.Visibility == Visibility.Visible) reviewReady.TrySetResult();
            }
            var visibility = DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(Border));
            visibility.AddValueChanged(panel.ReadingPreview, ReviewChanged);
            try
            {
                if (panel.ReadingPreview.Visibility != Visibility.Visible) TestDispatcher.Run(() =>
                    Task.WhenAny(pending, reviewReady.Task));
                Assert.That(handler.Payload, Is.Null);
                Assert.That(panel.ReadingValues.Text, Does.Contain("Editor.exe").And.Not.Contain("[[chart:"));
                panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { visibility.RemoveValueChanged(panel.ReadingPreview, ReviewChanged); }
        }
        TestDispatcher.Run(() => pending);

        Assert.That(handler.Payload, Does.Contain("[[chart:app-crashes]]"));
        var reply = panel.Lines[^1];
        var view = reply.Charts!.Single();
        Assert.That(view.Chart.Metric, Is.EqualTo(AiChartMetric.AppCrashCount));
        Assert.That(view.Chart.Points.Select(point => (point.Label, point.Value)),
            Is.EqualTo(new[] { ("Editor.exe", 2d), ("Player.exe", 1d) }));
        Assert.That(view.Rows[0].DisplayValue, Is.EqualTo("2"));
        Assert.That(view.Coverage, Does.Contain(Strings.AiCrashCoveragePartial).And.Not.Contain("Last 24 hours"));

        static IncidentEvent Crash(DateTimeOffset time, string app, string module) =>
            new(time, "Application Error", 1000, IncidentEventLevel.Error, "", 1,
                CrashSignature: new(CrashKind.Crash, app, "1.0", module, "1.0", 1, 1));
    }
}
