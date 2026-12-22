using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

public sealed class WindowsServiceStartupTests
{
    [TestCase(2u, false, true, ServiceStartupMode.Automatic, true)]
    [TestCase(2u, true, false, ServiceStartupMode.AutomaticDelayed, false)]
    [TestCase(3u, true, true, ServiceStartupMode.Manual, true)]
    [TestCase(4u, true, true, ServiceStartupMode.Disabled, false)]
    public void ClassifyMapsTheConfiguredStart(uint start, bool delayed, bool triggered, ServiceStartupMode mode,
        bool shownAsTriggered)
    {
        Assert.That(WindowsServiceStartup.Classify(start, delayed, triggered),
            Is.EqualTo(new ServiceStartup(mode, shownAsTriggered)));
    }

    [Test]
    public void ClassifyLeavesDriverStartTypesUnknown()
    {
        Assert.That(WindowsServiceStartup.Classify(1, false, false), Is.Null);
    }

    [Test]
    [Category("Integration")]
    public void ReadReturnsKnownServicesAndOmitsMissingOnes()
    {
        var types = WindowsServiceStartup.Read(["eventlog", "WinMon-no-such-service"], CancellationToken.None);
        Assert.That(types, Has.Count.EqualTo(1));
        Assert.That(types["EventLog"].Mode, Is.EqualTo(ServiceStartupMode.Automatic));
    }
}
