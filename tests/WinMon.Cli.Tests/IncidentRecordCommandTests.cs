using System.Diagnostics;
using MonCore.Monitoring;
using NUnit.Framework;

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

    private static IFrameSource ThrowingSource()
    {
        throw new AssertionException("Validation must complete before sampling.");
    }
}