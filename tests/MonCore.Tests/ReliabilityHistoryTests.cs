using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
public sealed class ReliabilityHistoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public void ListsOnlyReliabilityProblemsInThePeriodNewestFirst()
    {
        var entries = ReliabilityHistory.Build(
        [
            Event(-1, "Application Error", 1000), Event(1, "Application Error", 1000),
            Event(2, "Application Hang", 1002), Event(3, "disk", 7),
            Event(4, "Ntfs", 55), Event(5, "Ntfs", 98, IncidentEventLevel.Information),
            Event(6, "storahci", 129, IncidentEventLevel.Warning), Event(7, "Microsoft-Windows-Time-Service", 129),
            Event(8, "User32", 1074), Event(9, "Service Control Manager", 7034), Event(100, "disk", 7)
        ], Start, Start.AddHours(10));

        Assert.That(entries.Select(entry => entry.Kind), Is.EqualTo(new[]
        {
            ReliabilityKind.DiskError, ReliabilityKind.FileSystemError, ReliabilityKind.DiskError,
            ReliabilityKind.AppHang, ReliabilityKind.AppCrash
        }));
    }

    [Test]
    public void OneShutdownRecordedTwiceIsListedOnce()
    {
        var entries = ReliabilityHistory.Build(
        [
            Event(1, "Microsoft-Windows-Kernel-Power", 41), Event(1.02, "EventLog", 6008),
            Event(3, "Microsoft-Windows-Kernel-Power", 41), Event(5, "EventLog", 6008)
        ], Start, Start.AddDays(1));

        Assert.That(entries.Select(entry => (entry.Event.EventId, entry.Event.Timestamp)), Is.EqualTo(new[]
        {
            (6008, Start.AddHours(5)), (41, Start.AddHours(3)), (6008, Start.AddHours(1.02))
        }));
    }

    private static IncidentEvent Event(double hour, string provider, int id,
        IncidentEventLevel level = IncidentEventLevel.Error) => new(Start.AddHours(hour), provider, id, level, "");
}
