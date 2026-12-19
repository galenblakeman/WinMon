using System.Buffers.Binary;
using System.Diagnostics;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Stress;

namespace WinMon.Tests;

public sealed class StressWorkerProtocolTests
{
    [TestCase(0, WindowsStressPhase.Shader)]
    [TestCase(5, WindowsStressPhase.Shader)]
    [TestCase(10, WindowsStressPhase.Geometry)]
    [TestCase(15, WindowsStressPhase.Texture)]
    public void AutomaticPhasesCoverEqualPostRampIntervals(double elapsed, WindowsStressPhase expected)
    {
        Assert.That(StressWorker.PhaseAt(elapsed, 20, WindowsStressPhase.Automatic), Is.EqualTo(expected));
        var ticks = TimeSpan.FromSeconds(Math.Max(0, elapsed - 5)).Ticks;
        var durations = Enumerable.Range(0, 3).Select(index =>
            StressWorker.PhaseTicks(ticks, 20, WindowsStressPhase.Automatic, (WindowsStressPhase)index)).ToArray();
        Assert.That(durations.Sum(), Is.EqualTo(ticks));
        Assert.That(durations.All(value => value is >= 0 and <= 5 * TimeSpan.TicksPerSecond), Is.True);
    }

    [Test]
    public void PhaseDurationsPreserveStopwatchRoundingAndSinglePhaseIntervals()
    {
        var ticks = (TimeSpan.FromSeconds(1) - StressWorker.RampDuration(1)).Ticks + 1;
        Assert.That(Enumerable.Range(0, 3).Sum(index =>
            StressWorker.PhaseTicks(ticks, 1, WindowsStressPhase.Automatic, (WindowsStressPhase)index)),
            Is.EqualTo(ticks));
        Assert.That(StressWorker.PhaseTicks(ticks, 1, WindowsStressPhase.Geometry, WindowsStressPhase.Geometry),
            Is.EqualTo(ticks));
        Assert.That(StressWorker.PhaseTicks(ticks, 1, WindowsStressPhase.Geometry, WindowsStressPhase.Shader), Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PhaseTelemetryValidatesAndPublishesSeparateScores(bool invalid)
    {
        using var payload = new MemoryStream();
        payload.WriteByte(4);
        WriteScore(payload, 30, 0, 600);
        WriteScore(payload, 10, 100, 10);
        WriteScore(payload, 200, 10, invalid ? -300 : 300);
        payload.Write(new byte[8]);
        payload.Position = 0;
        var scores = new List<StressWork>();
        Assert.That(await StressWorker.ReadTelemetryAsync(payload, new byte[1], true, _ => Assert.Fail(), scores.Add,
            default), Is.True);
        Assert.That(scores, Has.Count.EqualTo(invalid ? 0 : 1));
        if (!invalid)
        {
            Assert.That(scores[0].Phases!.Select(phase => phase.Pixels), Is.EqualTo(new long[] { 100, 200, 300 }));
            Assert.That(scores[0].Phases!.Select(phase => phase.MeasurementTicks), Is.EqualTo(new long[] { 10, 10, 10 }));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task TelemetryRequiresCompletePacketsAndAnEnabledPreview(bool acceptPreview)
    {
        using var payload = new MemoryStream();
        payload.WriteByte(3);
        WriteScore(payload, 5, 0, 0);
        payload.WriteByte(3);
        WriteScore(payload, 0, 100, 100);
        payload.WriteByte(2);
        var preview = new byte[WindowsStressGraphics.PreviewBytes];
        preview[^1] = 7;
        payload.Write(preview);
        payload.Position = 0;
        var scores = new List<StressWork>();
        var pictures = new List<byte[]>();
        var result =
            await StressWorker.ReadTelemetryAsync(payload, new byte[1], acceptPreview, pictures.Add, scores.Add,
                default);
        Assert.That(scores, Is.EqualTo(new[] { new StressWork(5, 0, 0) }));
        Assert.That(result, Is.EqualTo(acceptPreview));
        Assert.That(pictures, Has.Count.EqualTo(acceptPreview ? 1 : 0));
        if (acceptPreview) Assert.That(pictures[0], Is.EqualTo(preview));
    }

    [TestCase(3)]
    [TestCase(9)]
    public async Task TruncatedOrUnknownTelemetryNeverPublishesAScore(int kind)
    {
        using var payload = new MemoryStream([(byte)kind, 1]);
        var result = await StressWorker.ReadTelemetryAsync(payload, new byte[1], true,
            _ => Assert.Fail("Unexpected preview"), _ => Assert.Fail("Unexpected score"), default);
        Assert.That(result, Is.False);
    }

    [Test]
    public async Task CpuWorkloadPublishesReadyAndAFullPostRampScore()
    {
        using var command = new StringReader("start");
        using var payload = new MemoryStream();
        Assert.That(StressWorker.Run([StressWorker.Argument, "1", "1", "-"], command, payload), Is.Zero);
        using var packets = new MemoryStream(payload.ToArray());
        Assert.That(packets.ReadByte(), Is.EqualTo(1));
        var scores = new List<StressWork>();
        Assert.That(await StressWorker.ReadTelemetryAsync(packets, new byte[1], false,
            _ => Assert.Fail("CPU worker sent a preview"), scores.Add, default), Is.True);
        Assert.That(scores, Is.Not.Empty);
        var final = scores[^1];
        var interval = TimeSpan.FromSeconds(1) - StressWorker.RampDuration(1);
        Assert.That(final.MeasurementTicks, Is.EqualTo(interval.Ticks).Within(2));
        Assert.That(final.CpuIterations, Is.Positive);
        Assert.That(final.GpuPixels, Is.Zero);
    }

    [TestCase("0", "1", "start")]
    [TestCase("1", "0", "start")]
    [TestCase("1", "1", "cancel")]
    [TestCase("bad", "1", "start")]
    public void InvalidSettingsOrStartSignalDoNotOpenAWorkload(string workers, string seconds, string start)
    {
        using var input = new StringReader(start);
        using var output = new MemoryStream();
        Assert.That(StressWorker.Run([StressWorker.Argument, workers, seconds, "-"], input, output), Is.EqualTo(87));
        Assert.That(output.Length, Is.Zero);
    }

    [TestCase("-1")]
    [TestCase("invalid")]
    [TestCase("2147483647")]
    public void InvalidPhaseIsRejectedBeforeTheWorkerConsumesItsStartSignal(string phase)
    {
        using var input = new StringReader("start");
        using var output = new MemoryStream();
        Assert.That(StressWorker.Run([StressWorker.Argument, "1", "1", "-", phase], input, output), Is.EqualTo(87));
        Assert.That(input.ReadLine(), Is.EqualTo("start"));
        Assert.That(output.Length, Is.Zero);
    }

    [Test]
    public void UnavailableGraphicsAdapterReturnsBeforeSendingWorkerReady()
    {
        using var input = new StringReader("start");
        using var output = new MemoryStream();
        var result = StressWorker.Run([StressWorker.Argument, "0", "1", "missing fixture adapter"], input, output);
        Assert.That(result, Is.EqualTo(20));
        Assert.That(output.Length, Is.Zero);
    }

    [TestCase(0, 1, nameof(StressOutcome.Completed))]
    [TestCase(20, 0, nameof(StressOutcome.GpuUnavailable))]
    [TestCase(21, 0, nameof(StressOutcome.GpuDeviceLost))]
    [TestCase(0, 9, nameof(StressOutcome.Failed))]
    [Test]
    [Category("Integration")]
    public async Task SupervisionPreservesTheReadyHandshakeAndExitStatus(int exitCode, int signal, string expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        int? readyId = null;
        var scores = new List<StressWork>();
        var outcome = await StressWorker.SuperviseAsync(1, 1, null, id => readyId = id,
            _ => Assert.Fail("Unexpected preview"), scores.Add, timeout.Token, start =>
            {
                var emit = signal == 0 ? "" : $"$output.WriteByte({signal});";
                if (signal == 1)
                {
                    using var packet = new MemoryStream();
                    packet.WriteByte(3);
                    WriteScore(packet, 5, 10, 0);
                    var data = Convert.ToBase64String(packet.ToArray());
                    emit +=
                        $"$payload = [Convert]::FromBase64String('{data}'); $output.Write($payload, 0, $payload.Length);";
                }

                return StartFixtureWorker(start,
                    $"$output = [Console]::OpenStandardOutput(); {emit} $output.Flush(); exit {exitCode}");
            });
        Assert.That(outcome.ToString(), Is.EqualTo(expected));
        Assert.That(readyId.HasValue, Is.EqualTo(signal == 1));
        Assert.That(scores, Is.EqualTo(signal == 1 ? new[] { new StressWork(5, 10, 0) } : []));
    }

    [Test]
    [Category("Integration")]
    public async Task CancelAfterReadyReapsTheOwnedWorker()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int? readyId = null;
        Assert.That(async () => await StressWorker.SuperviseAsync(1, 30, null, id =>
            {
                readyId = id;
                timeout.Cancel();
            }, _ => { }, _ => { }, timeout.Token, start => StartFixtureWorker(start,
                "$output = [Console]::OpenStandardOutput(); $output.WriteByte(1); $output.Flush(); Start-Sleep -Seconds 30")),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.That(readyId.GetValueOrDefault(), Is.Positive);
        Assert.That(() => Process.GetProcessById(readyId!.Value).Dispose(), Throws.ArgumentException);
    }

    private static Process? StartFixtureWorker(ProcessStartInfo start, string script)
    {
        start.FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        start.ArgumentList.Clear();
        foreach (var argument in new[]
                 {
                     "-NoProfile", "-NonInteractive", "-Command",
                     "if ([Console]::ReadLine() -ne 'start') { exit 87 }; " + script
                 })
            start.ArgumentList.Add(argument);
        return Process.Start(start);
    }

    private static void WriteScore(Stream output, long ticks, long cpu, long gpu)
    {
        Span<byte> bytes = stackalloc byte[24];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, ticks);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[8..], cpu);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[16..], gpu);
        output.Write(bytes);
    }
}
