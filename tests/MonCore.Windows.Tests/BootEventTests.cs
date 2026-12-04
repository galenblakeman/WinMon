using System.Xml.Linq;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class BootEventTests
{
    private static string Event(string provider = "Microsoft-Windows-Diagnostics-Performance", string id = "100",
        string duration = "43210") => new XElement("Event",
        new XElement("System", new XElement("Provider", new XAttribute("Name", provider)),
            new XElement("EventID", id),
            new XElement("TimeCreated", new XAttribute("SystemTime", "2026-12-04T12:00:00Z"))),
        new XElement("EventData", new XElement("Data", new XAttribute("Name", "BootTime"), duration))).ToString();

    [Test]
    public void ReadsWindowsReportedMillisecondsAndTimestamp()
    {
        Assert.That(WindowsHistoryEventReader.TryParseBootXml(Event(), out var boot), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(boot.Duration, Is.EqualTo(TimeSpan.FromMilliseconds(43210)));
            Assert.That(boot.Timestamp, Is.EqualTo(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero)));
        });
    }

    [TestCase("Other", "100", "43210")]
    [TestCase("Microsoft-Windows-Diagnostics-Performance", "101", "43210")]
    [TestCase("Microsoft-Windows-Diagnostics-Performance", "100", "0")]
    [TestCase("Microsoft-Windows-Diagnostics-Performance", "100", "86400001")]
    [TestCase("Microsoft-Windows-Diagnostics-Performance", "100", "bad")]
    public void RejectsUnrelatedOrInvalidRecords(string provider, string id, string duration)
    {
        Assert.That(WindowsHistoryEventReader.TryParseBootXml(Event(provider, id, duration), out _), Is.False);
    }
}
