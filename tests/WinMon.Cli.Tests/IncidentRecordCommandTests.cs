using System.Diagnostics;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Resources;

namespace WinMon.Cli.Tests;

[TestFixture]
public sealed class IncidentRecordCommandTests
{
    [TestCase]
    [TestCase("--threshold", "90", "--keep", "0")]
    [TestCase("--threshold", "90", "--keep", "101")]
    public void WatchRequiresAThresholdAndABoundedRetentionCount(params string[] options)
    {
        var command = IncidentCommands.Create(ThrowingSource, TextWriter.Null, TextWriter.Null);
        var parsed = command.Parse(["watch", Path.GetTempPath(), .. options]);

        Assert.That(parsed.Errors, Is.Not.Empty);
    }

    [Test]
    public async Task WatchRejectsAnOutOfRangeThresholdBeforeStartingSampling()
    {
        using var error = new StringWriter();
        var command = IncidentCommands.Create(ThrowingSource, TextWriter.Null, error);

        var exit = await command.Parse(["watch", Path.GetTempPath(), "--metric", "Cpu", "--threshold", "101"])
            .InvokeAsync();

        Assert.That(exit, Is.EqualTo(1));
        Assert.That(error.ToString(), Does.Contain("--threshold").And.Not.Contain("{0}"));
    }

    [TestCase("--duration", "301", "--metric", "cpu")]
    [TestCase("--metric", "ApplicationCpu")]
    [TestCase("--metric", "SecondaryDisk")]
    public async Task RecordRejectsInvalidUntriggeredCaptureOptions(params string[] options)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var sourceCreated = false;
        var command = IncidentCommands.Create(() =>
        {
            sourceCreated = true;
            return ThrowingSource();
        }, output, error);

        var exit = await command
            .Parse(["record", Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".wmincident"), .. options])
            .InvokeAsync();

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(1));
            Assert.That(error.ToString(), Is.Not.Empty);
            Assert.That(sourceCreated, Is.False);
        });
    }

    [Test]
    public async Task RecordRequiresThresholdForTargetedCapture()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var command = IncidentCommands.Create(ThrowingSource, output, error);

        var exit = await command.Parse([
            "record", Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".wmincident"),
            "--metric", "ApplicationCpu", "--target", "worker"
        ]).InvokeAsync();

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(1));
            Assert.That(error.ToString(), Does.Contain("--target"));
        });
    }

    [Test]
    public async Task RecordRejectsAnExistingOutputFileBeforeCreatingASampler()
    {
        var path = Path.GetTempFileName();
        try
        {
            const string existing = "existing recording";
            await File.WriteAllTextAsync(path, existing);
            using var output = new StringWriter();
            using var error = new StringWriter();
            var command = IncidentCommands.Create(ThrowingSource, output, error);

            var exit = await command.Parse(["record", path, "--metric", "cpu"]).InvokeAsync();

            Assert.Multiple(() =>
            {
                Assert.That(exit, Is.EqualTo(1));
                Assert.That(error.ToString(), Is.Not.Empty);
                Assert.That(File.ReadAllText(path), Is.EqualTo(existing));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task TextSummaryRendersTheSelectedObservation()
    {
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 25, [], 0) { IntervalSeconds = 1 };
        var recording = new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            [new IncidentObservation(sample, null, [], null, null)], CaptureMetric.Cpu, 0);
        using var output = new StringWriter();

        await IncidentCommands.WriteSummary(recording, [sample], CaptureMetric.Cpu, 0, "text", output);

        Assert.That(output.ToString(), Does.StartWith($"{sample.Timestamp:O}  Cpu  25 %"));
    }

    [TestCase(CaptureMetric.Process, "worker (42)", "12.5 % of a core", "--threshold 10, --for 5")]
    [TestCase(CaptureMetric.ApplicationCpu, "app", "12.5 % of a core", "--threshold 10, --for 5")]
    [TestCase(CaptureMetric.ServiceCpu, "app", "12.5 % of a core", "--threshold 10, --for 5")]
    [TestCase(CaptureMetric.ApplicationNetwork, "app", "12.5 Mbps", "--threshold 10, --for 5")]
    [TestCase(CaptureMetric.ServiceNetwork, "app", "12.5 Mbps", "--threshold 10, --for 5")]
    [TestCase(CaptureMetric.ApplicationMemory, "app", "12.5 MiB", "--threshold 10, --for 5")]
    [TestCase(CaptureMetric.ServiceMemory, "app", "12.5 MiB", "--threshold 10, --for 5")]
    [TestCase(CaptureMetric.Cpu, "app", "12.5 %", "--threshold 10, --for 5")]
    [TestCase(CaptureMetric.NetworkProbeLatency, "app", "12.5 ms", "--threshold 10, 3 {probes}")]
    [TestCase(CaptureMetric.NetworkProbeTimeout, "app", "{timeout}", "3 {probes}")]
    [TestCase(CaptureMetric.AppNotResponding, "app", "{frozen}", "--for 5")]
    [SetCulture("en-US")]
    [SetUICulture("en-US")]
    public async Task TextSummaryDescribesTheRuleThatFired(CaptureMetric metric, string target, string reading,
        string condition)
    {
        string Expand(string text) => text.Replace("{probes}", Strings.CaptureProbeCount)
            .Replace("{timeout}", Strings.NetworkProbeTimedOut)
            .Replace("{frozen}", Strings.FlightRecorderCrashNotResponding);
        var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 25, [], 0) { IntervalSeconds = 1 };
        var trigger = metric == CaptureMetric.Process
            ? new IncidentTrigger(metric, 10, 5, 12.5, "", new(42, 7, ProcessLifetimeDomain.WindowsFileTime), "worker")
            : new IncidentTrigger(metric, 10, 5, 12.5, "app", null, null)
                { ConsecutiveProbes = CaptureRules.IsProbeMetric(metric) ? 3 : null };
        var recording = new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            [new IncidentObservation(sample, null, [], null, null)], CaptureMetric.Cpu, 0) { Trigger = trigger };
        using var output = new StringWriter();

        await IncidentCommands.WriteSummary(recording, [sample], CaptureMetric.Cpu, 0, "text", output);

        Assert.That(output.ToString().ReplaceLineEndings("\n").Split('\n')[1],
            Is.EqualTo($"{sample.Timestamp:O}  {metric} {target}  {Expand(reading)}  ({Expand(condition)})"));
    }

    private static IFrameSource ThrowingSource()
    {
        throw new AssertionException("Validation must complete before sampling.");
    }
}