using MonCore.Headless;
using MonCore.Mcp;
using MonCore.Monitoring;
using MonCore.Terminal;
using NUnit.Framework;

namespace MonCore.Headless.Tests;

[TestFixture]
public sealed class TransportBoundaryTests
{
    [Test]
    public void McpTextStripsControlsWithoutSplittingSurrogatePairs()
    {
        var text = new string('a', 511) + "\ud83d\ude00" + "\nprivate";
        Assert.That(McpText.Safe(text), Is.EqualTo(new string('a', 511)));
        Assert.That(McpText.Safe("name\r\n\tvalue"), Is.EqualTo("namevalue"));
    }

    [Test]
    public void StaleMcpEnvelopeHidesDataUnlessHistoricalReadingWasRequested()
    {
        var frame = new PublishedFrame(1, new CapturedFrame(new MonitorSample(
            DateTimeOffset.UnixEpoch, 1, [], 0)), 0);
        var stale = McpObservationEnvelope.Create(frame, DateTimeOffset.UtcNow, false, "secret", count: 1);
        var historical = McpObservationEnvelope.Create(frame, DateTimeOffset.UtcNow, false, "saved", count: 1,
            allowHistorical: true);
        Assert.Multiple(() =>
        {
            Assert.That(stale.Status, Is.EqualTo("unavailable"));
            Assert.That(stale.Freshness, Is.EqualTo("stale"));
            Assert.That(stale.Data, Is.Null);
            Assert.That(stale.ReturnedCount, Is.Zero);
            Assert.That(historical.Data, Is.EqualTo("saved"));
            Assert.That(historical.ReturnedCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void SharedQueryKeepsCliAndMcpMeasurementsEqualWhileMcpOmitsPrivatePath()
    {
        var process = new ProcessUsage(42, 123, "visible", 37, 4096)
        {
            LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds,
            ImagePath = "/private/example"
        };
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 1, [process], 0)
            { IntervalSeconds = 1 };
        var queried = HeadlessQueries.ListProcesses([sample], ProcessSort.Cpu, "visible", 10,
            ProcessIdentityPolicy.ExactPaths).Processes.Single();
        var mcp = ProcessMetrics.From(queried);
        Assert.Multiple(() =>
        {
            Assert.That(mcp.CpuPercent, Is.EqualTo(queried.ObservedCpuPercent));
            Assert.That(mcp.WorkingSetBytes, Is.EqualTo(queried.WorkingSetBytes));
            Assert.That(mcp.Identity.StartToken, Is.EqualTo("123"));
            Assert.That(mcp.Identity.Domain, Is.EqualTo("UnixMicroseconds"));
            Assert.That(System.Text.Json.JsonSerializer.Serialize(mcp),
                Does.Not.Contain("/private/example"));
            Assert.That(HeadlessQueries.ListProcesses([sample], ProcessSort.Cpu, "private", 10,
                ProcessIdentityPolicy.ExactPaths).Processes, Is.Empty);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task BoundedCaptureClosesSourceOnCancellation(bool compatibilityOverload)
    {
        var source = new CaptureSource();
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        Assert.That(async () => await (compatibilityOverload
                ? HeadlessCapture.CollectAsync(() => source, ProcessIdentityPolicy.ExactPaths, 1, TimeProvider.System, stop.Token)
                : HeadlessCapture.CollectAsync(() => source, 1, TimeProvider.System, stop.Token)),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.Multiple(() =>
        {
            Assert.That(source.Captures, Is.EqualTo(1));
            Assert.That(source.Disposed, Is.True);
        });
    }

    [Test]
    public async Task PerformanceObserverConsumesBoundedPublicationsUnderOneLease()
    {
        var source = new CaptureSource();
        await using var runtime = new HeadlessRuntime(() => source, ProcessIdentityPolicy.ExactPaths,
            interval: TimeSpan.FromMilliseconds(10));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await using var lease = await runtime.AcquireAsync(stop.Token);
        var initial = await runtime.CurrentAsync(stop.Token);
        Assert.That(initial, Is.Not.Null);
        var observed = await HeadlessPerformanceObserver.ObserveAsync(runtime, initial!, null, 1, 1, stop.Token);
        Assert.Multiple(() =>
        {
            Assert.That(observed.Status, Is.EqualTo("ok"));
            Assert.That(observed.ActualDurationSeconds, Is.EqualTo(1));
            Assert.That(observed.Trend, Has.Length.EqualTo(1));
            Assert.That(observed.Metrics["cpuPercent"].ValidSampleCount, Is.GreaterThan(0));
        });
    }

    [Test]
    public void TerminalTextFitsUntrustedInput()
    {
        Assert.That(TerminalText.Fit("a\u001bb", 10), Is.EqualTo("ab"));
    }

    [Test]
    public void PortableChartsRenderAValidPointAndLeaveGapBlank()
    {
        var sample = new MonitorSample(DateTimeOffset.UtcNow, 1, [], 0)
            { IntervalSeconds = 1 };
        Assert.Multiple(() =>
        {
            Assert.That(TerminalChartPrimitives.Gauge(50, 4, false, "unavailable"),
                Is.EqualTo("##--"));
            Assert.That(TerminalChartPrimitives.Sparkline([sample], [100d], 100, 4, true),
                Is.EqualTo("   █"));
            Assert.That(TerminalChartPrimitives.Sparkline([sample with { IsGap = true }], [100d], 100, 4, true),
                Is.EqualTo("    "));
        });
    }

    [Test]
    public void TerminalNavigationKeepsSelectionVisibleAcrossRefreshAndPages()
    {
        TerminalRow[] rows =
        [
            new("one", ["one"], ""), new("two", ["two"], ""), new("three", ["three"], "")
        ];
        var afterMove = TerminalNavigation.Move(rows, "one", 0, 2, 2);
        var afterRefresh = TerminalNavigation.Reconcile(rows, afterMove.SelectedKey, afterMove.Offset, 2);
        Assert.Multiple(() =>
        {
            Assert.That(afterMove, Is.EqualTo(("three", 1)));
            Assert.That(afterRefresh, Is.EqualTo(afterMove));
            Assert.That(TerminalNavigation.Reconcile(rows, "removed", 5, 2),
                Is.EqualTo(("one", 0)));
        });
    }

    private sealed class CaptureSource : IFrameSource
    {
        public int Captures { get; private set; }
        public bool Disposed { get; private set; }

        public CapturedFrame Capture(SamplingOptions options)
        {
            Captures++;
            return new CapturedFrame(new MonitorSample(DateTimeOffset.UtcNow, 1, [], 0)
                { IntervalSeconds = 0.01 });
        }

        public void Reset() { }
        public void Dispose() => Disposed = true;
    }
}
