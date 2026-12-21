using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

[TestFixture]
public sealed class StartupLoadMatcherTests
{
    private static readonly AppUsage App = new("app", "app", @"C:\Program Files\Example\app.exe", "", "",
        12_000_000, 3_400_000, null, 1, 0, true, null);

    [TestCase(@"""C:\Program Files\Example\app.exe"" --minimized", true)]
    [TestCase(@"C:\Program Files\Example\app.exe --minimized", true)]
    [TestCase(@"""C:\Program Files\Example\app.exe""", true)]
    [TestCase(@"C:\Program Files\Example\app.exe", true)]
    [TestCase(@"C:\Program Files\Example\app.exe.bak", false)]
    [TestCase(@"C:\Program Files\Other\app.exe", false)]
    [TestCase(@"C:\Program Files\Example\app.lnk", false)]
    public void LinksOnlyAnExactExecutablePath(string command, bool matches)
    {
        var entry = new StartupEntry("Example", WindowsStartupSource.UserRun, command, "location");
        Assert.That(StartupLoadMatcher.Match(entry, [App]) is not null, Is.EqualTo(matches));
    }

    [Test]
    public void CaptureFreezesOnceAtTwoMinutesWithoutReadingUsageEarly()
    {
        var calls = 0;
        IReadOnlyList<AppUsage> apps = [App];
        var capture = new StartupLoadCapture(() =>
        {
            calls++;
            return apps;
        });
        var since = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        Assert.That(capture.Observe(since, since.AddSeconds(119)), Is.Null);
        Assert.That(calls, Is.Zero);
        var frozen = capture.Observe(since, since.AddSeconds(120));
        Assert.That(frozen, Is.Not.Null);
        apps = [];
        Assert.That(capture.Observe(since, since.AddSeconds(121)), Is.Null);
        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(capture.Snapshot, Is.SameAs(frozen));
            Assert.That(frozen!.Apps, Is.EquivalentTo(new[] { App }));
        });
    }
}
