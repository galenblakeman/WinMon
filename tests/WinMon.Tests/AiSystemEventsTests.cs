using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiSystemEventsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddDays(1);

    private static IncidentEvent Event(string provider, int id, int hour,
        IncidentEventLevel level = IncidentEventLevel.Error) =>
        new(Start.AddHours(hour), provider, id, level, @"Message with C:\Users\private\path");

    private static IncidentEventResult Result(IncidentEventCoverageStatus status, params IncidentEvent[] events) =>
        new(events, [new IncidentEventLogCoverage("System", status)], false);

    [Test]
    public void CountsCategoriesInSeverityOrderWithoutMessages()
    {
        var text = AiSystemEvents.Format(Result(IncidentEventCoverageStatus.Complete,
            Event("Microsoft-Windows-WindowsUpdateClient", 19, 2, IncidentEventLevel.Information),
            Event("Display", 4101, 3, IncidentEventLevel.Warning),
            Event("Microsoft-Windows-Kernel-Power", 41, 4),
            Event("EventLog", 6008, 5),
            Event("User32", 1074, 9, IncidentEventLevel.Information),
            Event("stornvme", 129, 6, IncidentEventLevel.Warning),
            Event("Ntfs", 98, 7, IncidentEventLevel.Information),
            Event("Microsoft-Windows-WindowsUpdateClient", 43, 8, IncidentEventLevel.Information),
            Event("Microsoft-Windows-Kernel-Power", 41, 30)), Start, End);

        Assert.That(text, Does.Contain(Strings.Format(Strings.AiSystemEventRow, Strings.AiSystemEventUnexpectedShutdown, 2,
                AiSkillData.Timestamp(Start.AddHours(5))))
            .And.Contain(Strings.Format(Strings.AiSystemEventRow, Strings.AiSystemEventStorage, 1,
                AiSkillData.Timestamp(Start.AddHours(6))))
            .And.Contain(Strings.Format(Strings.AiSystemEventRow, Strings.AiSystemEventPlannedShutdown, 1,
                AiSkillData.Timestamp(Start.AddHours(9))))
            .And.Contain(Strings.AiSystemEventDisplay).And.Contain(Strings.AiSystemEventUpdateInstalled)
            .And.Not.Contain(Strings.AiSystemEventFileSystem).And.Not.Contain(Strings.AiSystemEventsPartial)
            .And.Not.Contain("private"));
        Assert.That(text!.IndexOf(Strings.AiSystemEventUnexpectedShutdown, StringComparison.Ordinal),
            Is.LessThan(text.IndexOf(Strings.AiSystemEventUpdateInstalled, StringComparison.Ordinal)));
    }

    [Test]
    public void ReportsEmptyPartialAndUnreadableLogs()
    {
        Assert.That(AiSystemEvents.Format(Result(IncidentEventCoverageStatus.Complete), Start, End),
            Does.Contain(Strings.AiSystemEventsNone));
        Assert.That(AiSystemEvents.Format(Result(IncidentEventCoverageStatus.TimedOut,
                Event("Ntfs", 55, 1)), Start, End),
            Does.Contain(Strings.AiSystemEventsPartial).And.Contain(Strings.AiSystemEventFileSystem));
        Assert.That(AiSystemEvents.Format(Result(IncidentEventCoverageStatus.Unreadable), Start, End), Is.Null);
    }

    [TestCase("""{"scope":"system_events"}""", true)]
    [TestCase("""{"scope":"system_events","start":"2026-12-19T00:00","end":"2026-12-20T00:00"}""", true)]
    [TestCase("""{"scope":"system_events","application":"disk"}""", false)]
    public void ModelToolAcceptsOnlyScopeAndPeriod(string json, bool valid)
    {
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new { type = "tool_use", id = "case_1", name = "read_winmon_data",
                input = JsonSerializer.Deserialize<JsonElement>(json) }
        }));
        var tool = new AiDataTool(AiDataSources.SystemEvents);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        if (valid)
            Assert.That(tool.Complete().Single().Request.Sources, Is.EqualTo(AiDataSources.SystemEvents));
        else
            Assert.That(tool.Complete().Single().Rejection, Is.Not.Null);
    }

    [Test]
    public void UsesTheCrashPeriodRules()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var range = AiQuestionRange.Resolve(new AiSkillRequest(AiDataSources.SystemEvents),
            "Did my PC shut down unexpectedly?", now, TimeZoneInfo.Utc);
        Assert.That(range?.CrashStart, Is.EqualTo(now.AddHours(-24)));
        Assert.That(range?.CrashEnd, Is.EqualTo(now));
    }
}
