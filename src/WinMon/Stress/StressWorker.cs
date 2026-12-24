using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using MonCore.Windows.Monitoring;

namespace WinMon.Stress;

internal enum StressOutcome
{
    Completed,
    Stopped,
    TemperatureLimit,
    SensorLost,
    Failed,
    GpuUnavailable,
    GpuDeviceLost
}

internal sealed record StressWork(long MeasurementTicks, long CpuIterations, long GpuPixels)
{
    internal const int Version = 2;
    internal StressPhaseWork[]? Phases { get; init; }
    internal long TextureBytes { get; init; }
    internal double CpuMillionsPerMinute => PerMinute(CpuIterations, 1_000_000);
    internal double GpuBillionsPerMinute => PerMinute(GpuPixels, 1_000_000_000);

    private double PerMinute(long work, double scale)
    {
        return work / scale * TimeSpan.TicksPerMinute / MeasurementTicks;
    }
}

internal sealed record StressPhaseWork(WindowsStressPhase Phase, long MeasurementTicks, long Pixels)
{
    internal double BillionsPerMinute => Pixels / 1_000_000_000d * TimeSpan.TicksPerMinute / MeasurementTicks;
}

internal static class StressWorker
{
    internal const int MaximumSeconds = 1800;
    internal const string Argument = "--stress-test-worker";
    private const string StartSignal = "start";
    private const byte ReadySignal = 1;
    private const byte PreviewPacket = 2;
    private const byte WorkPacket = 3;
    private const byte PhaseWorkPacket = 4;
    private const int WorkBytes = 3 * sizeof(long);
    private const int PhaseWorkBytes = WorkBytes + 7 * sizeof(long);
    private const int CpuBatch = 16384;
    private static readonly TimeSpan WorkInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan PreviewInterval = TimeSpan.FromMilliseconds(125);
    private const int GpuUnavailable = 20;
    private const int GpuDeviceLost = 21;
    private static long _checksum;

    internal static bool ValidSettings(int workers, int seconds, string? adapter)
    {
        return workers >= 0 && workers <= Environment.ProcessorCount && seconds is >= 1 and <= MaximumSeconds &&
               (workers > 0 || adapter is not null);
    }

    internal static async Task<StressOutcome> SuperviseAsync(int workers, int seconds, string? adapter,
        Action<int> ready, Action<byte[]> preview, Action<StressWork> work, CancellationToken token,
        Func<ProcessStartInfo, Process?>? launch = null, WindowsStressPhase workload = WindowsStressPhase.Automatic)
    {
        using var job = new WindowsStressJob();
        var start = LaunchInfo(Argument);
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.CreateNoWindow = true;
        start.ArgumentList.Add(workers.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(seconds.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(adapter ?? "-");
        start.ArgumentList.Add(((int)workload).ToString(CultureInfo.InvariantCulture));
        using var child = (launch is null ? Process.Start(start) : launch(start))
                          ?? throw new InvalidOperationException("The workload process did not start.");
        try
        {
            job.Assign(child);
        }
        catch
        {
            // The worker waits for the start signal. Closing its input makes it exit before doing any work.
            child.StandardInput.Close();
            throw;
        }

        try
        {
            return await WatchWorkerAsync(child, seconds, adapter is not null, ready, preview, work, token)
                .ConfigureAwait(false);
        }
        finally
        {
            // Terminate before returning a stop result, and reap the process after cancellation.
            job.Dispose();
            if (!child.HasExited)
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
    }

    private static async Task<StressOutcome> WatchWorkerAsync(Process child, int seconds, bool acceptPreview,
        Action<int> ready, Action<byte[]> preview, Action<StressWork> work, CancellationToken token)
    {
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
        startup.CancelAfter(TimeSpan.FromSeconds(15));
        await child.StandardInput.WriteLineAsync(StartSignal.AsMemory(), startup.Token).ConfigureAwait(false);
        await child.StandardInput.FlushAsync(startup.Token).ConfigureAwait(false);
        var output = child.StandardOutput.BaseStream;
        var signal = new byte[1];
        var started = await output.ReadAsync(signal, startup.Token).AsTask().WaitAsync(startup.Token)
            .ConfigureAwait(false) != 0;
        if (started)
        {
            if (signal[0] != ReadySignal) return StressOutcome.Failed;
            ready(child.Id);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds + 10));
        if (started && !await ReadTelemetryAsync(output, signal, acceptPreview, preview, work, deadline.Token)
                .ConfigureAwait(false))
            return StressOutcome.Failed;
        await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        return child.ExitCode switch
        {
            0 when started => StressOutcome.Completed,
            GpuUnavailable => StressOutcome.GpuUnavailable,
            GpuDeviceLost => StressOutcome.GpuDeviceLost,
            _ => StressOutcome.Failed
        };
    }

    internal static async Task<bool> ReadTelemetryAsync(Stream output, byte[] signal, bool acceptPreview,
        Action<byte[]> preview, Action<StressWork> work, CancellationToken token)
    {
        while (await ReadOutputAsync(output, signal, token).ConfigureAwait(false) != 0)
        {
            var size = signal[0] switch
            {
                PreviewPacket when acceptPreview => WindowsStressGraphics.PreviewBytes,
                WorkPacket => WorkBytes,
                PhaseWorkPacket => PhaseWorkBytes,
                _ => 0
            };
            if (size == 0) return false;
            var payload = new byte[size];
            if (await ReadOutputAsync(output, payload, token).ConfigureAwait(false) != size) return false;
            if (signal[0] == PreviewPacket) preview(payload);
            else PublishWork(payload, work);
        }

        return true;
    }

    private static void PublishWork(byte[] payload, Action<StressWork> work)
    {
        var score = new StressWork(BinaryPrimitives.ReadInt64LittleEndian(payload),
            BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(8)),
            BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(16)));
        if (payload.Length == PhaseWorkBytes)
        {
            if (ReadPhaseWork(payload, score) is not { } phases) return;
            var textureBytes = BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(72));
            if (textureBytes is not (0 or 4 * 1024 * 1024 or 16 * 1024 * 1024 or 64 * 1024 * 1024)) return;
            score = score with { Phases = phases, TextureBytes = textureBytes };
        }
        if (score is { MeasurementTicks: > 0, CpuIterations: >= 0, GpuPixels: >= 0 }) work(score);
    }

    private static StressPhaseWork[]? ReadPhaseWork(byte[] payload, StressWork score)
    {
        var phases = new StressPhaseWork[3];
        for (var index = 0; index < phases.Length; index++)
        {
            var offset = WorkBytes + index * 16;
            var ticks = BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(offset));
            var pixels = BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(offset + 8));
            if (ticks < 0 || ticks > score.MeasurementTicks || pixels < 0 || (ticks == 0 && pixels > 0)) return null;
            phases[index] = new StressPhaseWork((WindowsStressPhase)index, ticks, pixels);
        }
        if (phases.Sum(phase => (decimal)phase.Pixels) != score.GpuPixels ||
            phases.Sum(phase => (decimal)phase.MeasurementTicks) != score.MeasurementTicks) return null;
        return phases;
    }

    // A redirected pipe may still be reading when Stop is clicked. Allow job cleanup to interrupt it.
    private static Task<int> ReadOutputAsync(Stream output, byte[] buffer, CancellationToken token)
    {
        return output.ReadAtLeastAsync(buffer, buffer.Length, false, token).AsTask().WaitAsync(token);
    }

    private static ProcessStartInfo LaunchInfo(string argument)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        start.ArgumentList.Add(argument);
        return start;
    }

    internal static int Run(string[] arguments, TextReader? input = null, Stream? output = null)
    {
        if (ReadArguments(arguments) is not { } configuration) return 87;
        var (workers, seconds, adapter, workload) = configuration;
        if (!ValidSettings(workers, seconds, adapter) ||
            (input is null && (!Console.IsInputRedirected || !Console.IsOutputRedirected)) ||
            (input ?? Console.In).ReadLine() != StartSignal)
            return 87;

        WindowsStressGraphics? graphics = null;
        if (adapter is not null)
            try
            {
                graphics = new WindowsStressGraphics(adapter, workload);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException
                                           or DllNotFoundException)
            {
                return GpuUnavailable;
            }

        using (graphics)
        {
            return RunWorkload(workers, seconds, graphics, output, workload);
        }
    }

    private static (int Workers, int Seconds, string? Adapter, WindowsStressPhase Workload)? ReadArguments(string[] arguments)
    {
        var workload = WindowsStressPhase.Automatic;
        if (arguments.Length == 5)
        {
            if (!int.TryParse(arguments[4], NumberStyles.None, CultureInfo.InvariantCulture, out var mode) ||
                mode < 0 || mode > (int)WindowsStressPhase.Automatic) return null;
            workload = (WindowsStressPhase)mode;
            arguments = arguments[..4];
        }
        if (arguments is not [Argument, var workerText, var durationText, var adapterText] ||
            !int.TryParse(workerText, NumberStyles.None, CultureInfo.InvariantCulture, out var workers) ||
            !int.TryParse(durationText, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return null;

        return (workers, seconds, adapterText == "-" ? null : adapterText, workload);
    }

    private static int RunWorkload(int workers, int seconds, WindowsStressGraphics? graphics, Stream? outputStream,
        WindowsStressPhase workload)
    {
        using (var duration = new CancellationTokenSource())
        {
            using var output = outputStream ?? Console.OpenStandardOutput();
            output.WriteByte(ReadySignal);
            output.Flush();
            var startedAt = Stopwatch.GetTimestamp();
            var ramp = RampDuration(seconds);
            var measureFrom = startedAt + (long)(ramp.TotalSeconds * Stopwatch.Frequency);
            var measureUntil = startedAt + seconds * Stopwatch.Frequency;
            // The loop ends on the clock that scores the work. This coarser timer only frees a stalled GPU wait.
            duration.CancelAfter(TimeSpan.FromSeconds(seconds + 1));
            var cpu = new List<Task>(workers);
            var counters = new CpuWorkCounter[workers];
            var packets = Channel.CreateBounded<WorkerPacket>(new BoundedChannelOptions(2)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.DropOldest
            });
            var writer = WritePacketsAsync(packets.Reader, output);
            try
            {
                var nextPreview = TimeSpan.Zero;
                var nextWork = ramp + WorkInterval;
                while (!duration.IsCancellationRequested && Stopwatch.GetTimestamp() < measureUntil)
                {
                    var elapsed = Stopwatch.GetElapsedTime(startedAt);
                    var target = workers == 0 ? 0 : 1 + (int)((workers - 1) * Math.Min(1, elapsed / ramp));
                    while (cpu.Count < target && !duration.IsCancellationRequested)
                    {
                        var counter = counters[cpu.Count] = new CpuWorkCounter();
                        cpu.Add(Task.Factory.StartNew(() => BurnCpu(counter, measureFrom, measureUntil, duration.Token),
                            CancellationToken.None,
                            TaskCreationOptions.LongRunning, TaskScheduler.Default));
                    }

                    if (elapsed >= nextWork)
                    {
                        nextWork = elapsed + WorkInterval;
                        packets.Writer.TryWrite(WorkAt(Stopwatch.GetTimestamp()));
                    }

                    if (graphics is not null)
                    {
                        if (elapsed >= nextPreview)
                        {
                            nextPreview = elapsed + PreviewInterval;
                            if (graphics.CapturePreview((float)elapsed.TotalSeconds, out var frame))
                                packets.Writer.TryWrite(new WorkerPacket(PreviewPacket, frame));
                        }

                        graphics.DrawBatch(duration.Token, measureFrom, measureUntil,
                            PhaseAt(elapsed.TotalSeconds, seconds, workload));
                    }
                    else
                    {
                        var remaining = TimeSpan.FromSeconds(seconds) - elapsed;
                        var wait = cpu.Count == workers ? WorkInterval : TimeSpan.FromMilliseconds(25);
                        if (remaining > TimeSpan.Zero) duration.Token.WaitHandle.WaitOne(remaining < wait ? remaining : wait);
                    }
                }
            }
            catch (COMException)
            {
                return GpuDeviceLost;
            }
            finally
            {
                duration.Cancel();
                Task.WaitAll(cpu.ToArray());
                packets.Writer.TryComplete();
                writer.GetAwaiter().GetResult();
            }

            var final = WorkAt(Stopwatch.GetTimestamp());
            output.WriteByte(final.Kind);
            output.Write(final.Payload);
            return 0;

            WorkerPacket WorkAt(long timestamp)
            {
                var ticks = Stopwatch.GetElapsedTime(measureFrom, Math.Min(timestamp, measureUntil)).Ticks;
                var payload = new byte[graphics is null ? WorkBytes : PhaseWorkBytes];
                long iterations = 0;
                for (var i = 0; i < cpu.Count; i++)
                    iterations += Volatile.Read(ref counters[i].Iterations);
                BinaryPrimitives.WriteInt64LittleEndian(payload, ticks);
                BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(8), iterations);
                BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(16), graphics?.CompletedPixels ?? 0);
                if (graphics is not null)
                {
                    BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(72), graphics.TextureBytes);
                    for (var index = 0; index < 3; index++)
                    {
                        var phase = (WindowsStressPhase)index;
                        var phaseTicks = PhaseTicks(ticks, seconds, workload, phase);
                        var offset = WorkBytes + index * 16;
                        BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(offset), phaseTicks);
                        BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(offset + 8), graphics.CompletedPhasePixels(phase));
                    }
                }
                return new WorkerPacket(graphics is null ? WorkPacket : PhaseWorkPacket, payload);
            }
        }
    }

    internal static WindowsStressPhase PhaseAt(double elapsedSeconds, int seconds, WindowsStressPhase workload)
    {
        if (workload != WindowsStressPhase.Automatic) return workload;
        var ramp = RampDuration(seconds).TotalSeconds;
        return (WindowsStressPhase)Math.Clamp((int)((elapsedSeconds - ramp) * 3 / (seconds - ramp)), 0, 2);
    }

    internal static long PhaseTicks(long measuredTicks, int seconds, WindowsStressPhase workload, WindowsStressPhase phase)
    {
        if (workload != WindowsStressPhase.Automatic) return workload == phase ? measuredTicks : 0;
        var total = (TimeSpan.FromSeconds(seconds) - RampDuration(seconds)).Ticks;
        var start = total * (int)phase / 3;
        var end = total * ((int)phase + 1) / 3;
        // Stopwatch conversion can round the full interval one tick beyond TimeSpan arithmetic.
        if (phase == WindowsStressPhase.Texture) end = Math.Max(end, measuredTicks);
        return Math.Clamp(measuredTicks - start, 0, end - start);
    }

    internal static TimeSpan RampDuration(int seconds)
    {
        return TimeSpan.FromSeconds(Math.Min(5, seconds / 3d));
    }

    private static async Task WritePacketsAsync(ChannelReader<WorkerPacket> packets, Stream output)
    {
        var header = new byte[1];
        await foreach (var packet in packets.ReadAllAsync().ConfigureAwait(false))
        {
            header[0] = packet.Kind;
            await output.WriteAsync(header).ConfigureAwait(false);
            await output.WriteAsync(packet.Payload).ConfigureAwait(false);
        }
    }

    private static void BurnCpu(CpuWorkCounter counter, long measureFrom, long measureUntil, CancellationToken token)
    {
        var value = 0x9e3779b97f4a7c15UL ^ (uint)Environment.CurrentManagedThreadId;
        var started = Stopwatch.GetTimestamp();
        long iterations = 0;
        while (!token.IsCancellationRequested)
        {
            for (var i = 0; i < CpuBatch; i++)
            {
                value ^= value >> 12;
                value ^= value << 25;
                value ^= value >> 27;
                value *= 0x2545f4914f6cdd1dUL;
            }

            var finished = Stopwatch.GetTimestamp();
            if (started >= measureFrom && finished <= measureUntil)
                Volatile.Write(ref counter.Iterations, iterations += CpuBatch);
            started = finished;
        }

        Interlocked.Exchange(ref _checksum, unchecked((long)value));
    }

    private sealed class CpuWorkCounter
    {
        public long Iterations;
    }

    private readonly record struct WorkerPacket(byte Kind, byte[] Payload);
}
