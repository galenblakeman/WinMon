using NUnit.Framework;
using WinMon.Ai;

namespace WinMon.Tests;

[TestFixture]
[SetCulture("en-US")]
[SetUICulture("en-US")]
internal sealed class AiMetricSelectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);

    [TestCase("GPU usage over the last 24 hours", "GPU utilization yesterday")]
    [TestCase("RAM usage over the last 24 hours", "RAM usage yesterday")]
    [TestCase("memory commit over the last 24 hours", "memory commit yesterday")]
    [TestCase("paging reads over the last 24 hours", "paging reads yesterday")]
    [TestCase("primary disk activity over the last 24 hours", "primary disk activity yesterday")]
    [TestCase("When did second disk activity peak in the last 2 hours?", "second disk activity yesterday")]
    [TestCase("CPU usage over the last 24 hours", "CPU usage yesterday")]
    [TestCase("Show top apps by disk I/O today", "Show top apps by disk I/O over yesterday")]
    [TestCase("Show top apps by GPU time today", "Show top apps by GPU time over yesterday")]
    [TestCase("Write a short poem", null)]
    public void RangeReplyKeepsTheEarlierMetric(string question, string? expected) =>
        Assert.That(AiDataIntent.HistoryRangeFollowUp("yesterday",
            [new("user", question), new("assistant", "Reading")]), Is.EqualTo(expected));

    [Test]
    public void RangeReplyNeedsAnAnsweredQuestion() =>
        Assert.That(AiDataIntent.HistoryRangeFollowUp("yesterday",
            [new("user", "CPU usage today"), new("user", "Again")]), Is.Null);
}
