using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class WindowsAssemblyBoundaryTests
{
    [Test]
    public void WindowsAdapter_DependsOnCoreButNotOnTheApplicationOrUiFramework()
    {
        var references = typeof(WindowsFrameSource).Assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name).ToArray();
        Assert.That(references, Does.Contain("MonCore"));
        Assert.That(references, Has.None.Matches<string>(name =>
            name is not null && (name == "WinMon" || name.StartsWith("Presentation", StringComparison.Ordinal) ||
                                 name.StartsWith("System.Windows.Forms", StringComparison.Ordinal) ||
                                 name.StartsWith("Avalonia", StringComparison.Ordinal))));
    }

    [Test]
    [Category("Integration")]
    public void WindowsFrameSource_AdvertisesActionsAndPerSampleAvailabilityRemainsSeparate()
    {
        using IFrameSource source = new WindowsFrameSource();
        Assert.Multiple(() =>
        {
            Assert.That(source.Capabilities.SystemMetrics.HasFlag(SystemMetricCapabilities.Cpu), Is.True);
            Assert.That(source.Capabilities.ProcessActions.HasFlag(ProcessActionCapabilities.Terminate), Is.True);
            Assert.That(source.Capabilities.ProcessMetrics.HasFlag(ProcessMetricCapabilities.Gpu), Is.True);
        });
    }

    [Test]
    [Category("Integration")]
    public void WindowsFrameSource_CapturesTimedAndUntimedFrames()
    {
        using var source = new WindowsFrameSource();
        var options = new SamplingOptions();
        var first = source.Capture(options);
        var performance = default(CollectorPerformanceObservation);
        var second = ((IPerformanceFrameSource)source).Capture(options, ref performance);
        Assert.Multiple(() =>
        {
            Assert.That(first.Full, Is.Not.Null);
            Assert.That(second.Full, Is.Not.Null);
            Assert.That(performance.ServiceEnumerationOutcome,
                Is.AnyOf(CollectorStageOutcome.Available, CollectorStageOutcome.Unavailable));
            Assert.That(performance.CpuOutcome,
                Is.AnyOf(CollectorStageOutcome.Available, CollectorStageOutcome.Unavailable));
            Assert.That(performance.ResourceOutcome, Is.EqualTo(CollectorStageOutcome.Available));
            Assert.That(performance.ConnectionsOutcome,
                Is.AnyOf(CollectorStageOutcome.Available, CollectorStageOutcome.Unavailable));
            Assert.That(performance.ServiceTreeOutcome, Is.EqualTo(CollectorStageOutcome.Available));
            Assert.That(performance.ServiceEnumerationTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(performance.CpuTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(performance.ResourceTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(performance.ConnectionsTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(performance.ServiceTreeTicks, Is.GreaterThanOrEqualTo(0));
        });
    }

    [Test]
    [Category("Integration")]
    public void WindowsFrameSource_AdmitsAnExplicitLoopbackLatencyProbe()
    {
        using var source = new WindowsFrameSource();
        var frame = source.Capture(new SamplingOptions { NetworkProbeTargets = ["127.0.0.1"] });
        Assert.That(frame.Full, Is.Not.Null);
    }
}
