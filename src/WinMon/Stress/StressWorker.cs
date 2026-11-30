using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using MonCore.Windows.Monitoring;

namespace WinMon.Stress;

internal enum StressOutcome { Completed, Stopped, TemperatureLimit, SensorLost, Failed, GpuUnavailable, GpuDeviceLost }

internal static class StressWorker
{
    internal const int MaximumSeconds = 1800;
    internal const string Argument = "--stress-test-worker";
    private const string StartSignal = "start";
    private const string ReadySignal = "ready";
    private const int GpuUnavailable = 20;
    private const int GpuDeviceLost = 21;
    private static long _checksum;

    internal static bool ValidSettings(int workers, int seconds, string? adapter) =>
        workers >= 0 && workers <= Environment.ProcessorCount && seconds is >= 1 and <= MaximumSeconds &&
        (workers > 0 || adapter is not null);

    internal static async Task<StressOutcome> SuperviseAsync(int workers, int seconds, string? adapter,
        Action ready, CancellationToken token)
    {
        using var job = new WindowsStressJob();
        var start = LaunchInfo(Argument);
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.CreateNoWindow = true;
        start.ArgumentList.Add(workers.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(seconds.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(adapter ?? "-");
        using var child = Process.Start(start) ?? throw new InvalidOperationException("The workload process did not start.");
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
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
            startup.CancelAfter(TimeSpan.FromSeconds(15));
            await child.StandardInput.WriteLineAsync(StartSignal.AsMemory(), startup.Token).ConfigureAwait(false);
            await child.StandardInput.FlushAsync(startup.Token).ConfigureAwait(false);
            var signal = await child.StandardOutput.ReadLineAsync(startup.Token).ConfigureAwait(false);
            if (signal == ReadySignal) ready();
            else if (signal is not null) return StressOutcome.Failed;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(seconds + 10));
            await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return child.ExitCode switch
            {
                0 when signal == ReadySignal => StressOutcome.Completed,
                GpuUnavailable => StressOutcome.GpuUnavailable,
                GpuDeviceLost => StressOutcome.GpuDeviceLost,
                _ => StressOutcome.Failed
            };
        }
        finally
        {
            // Terminate before returning a stop result, and reap the process after cancellation.
            job.Dispose();
            if (!child.HasExited)
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
    }

    internal static ProcessStartInfo LaunchInfo(string argument)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        start.ArgumentList.Add(argument);
        return start;
    }

    internal static int Run(string[] arguments)
    {
        if (arguments is not [Argument, var workerText, var durationText, var adapterText] ||
            !int.TryParse(workerText, NumberStyles.None, CultureInfo.InvariantCulture, out var workers) ||
            !int.TryParse(durationText, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return 87;

        var adapter = adapterText == "-" ? null : adapterText;
        if (!ValidSettings(workers, seconds, adapter) || !Console.IsInputRedirected ||
            !Console.IsOutputRedirected || Console.ReadLine() != StartSignal)
            return 87;

        WindowsStressGraphics? graphics = null;
        if (adapter is not null)
        {
            try { graphics = new WindowsStressGraphics(adapter); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or DllNotFoundException)
            {
                return GpuUnavailable;
            }
        }

        using (graphics)
        using (var duration = new CancellationTokenSource())
        {
            Console.WriteLine(ReadySignal);
            Console.Out.Flush();
            duration.CancelAfter(TimeSpan.FromSeconds(seconds));
            var cpu = new List<Task>(workers);
            try
            {
                for (var i = 0; i < workers; i++)
                    cpu.Add(Task.Factory.StartNew(() => BurnCpu(duration.Token), CancellationToken.None,
                        TaskCreationOptions.LongRunning, TaskScheduler.Default));

                if (graphics is null)
                    duration.Token.WaitHandle.WaitOne();
                else
                    while (!duration.IsCancellationRequested)
                        graphics.DrawBatch(duration.Token);

                return 0;
            }
            catch (COMException)
            {
                return GpuDeviceLost;
            }
            finally
            {
                duration.Cancel();
                Task.WaitAll(cpu.ToArray());
            }
        }
    }

    private static void BurnCpu(CancellationToken token)
    {
        var value = 0x9e3779b97f4a7c15UL ^ (uint)Environment.CurrentManagedThreadId;
        while (!token.IsCancellationRequested)
        {
            for (var i = 0; i < 16384; i++)
            {
                value ^= value >> 12;
                value ^= value << 25;
                value ^= value >> 27;
                value *= 0x2545f4914f6cdd1dUL;
            }
        }

        Interlocked.Exchange(ref _checksum, unchecked((long)value));
    }
}
