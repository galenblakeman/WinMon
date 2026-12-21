using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace WinMon.NetworkProbe;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static async Task<int> Main(string[] args)
    {
        if (args is ["--worker"]) return await RunWorkerAsync();
        if (args is not ["--output", var output])
        {
            Console.Error.WriteLine("Usage: WinMon.NetworkProbe --output <new-report.json>");
            return 2;
        }

        FileStream report;
        try
        {
            output = Path.GetFullPath(output);
            if (Path.GetDirectoryName(output) is { } directory) Directory.CreateDirectory(directory);
            report = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            if (ex is IOException && File.Exists(output))
                Console.Error.WriteLine("Refusing to replace an existing report.");
            else
                Console.Error.WriteLine($"Cannot create report '{output}': {ex.Message}");
            return 2;
        }

        try
        {
            await using (report)
            {
                return await RunCaptureAsync(report);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Cannot write report '{output}': {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunWorkerAsync()
    {
        try
        {
            return await SocketWorkload.RunAsync();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Socket workload failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunCaptureAsync(FileStream report)
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            lifetime.Cancel();
        };
        Console.CancelKeyPress += cancel;
        var elevated = IsElevated();
        string? sessionName = null;
        var phases = new List<PhaseResult>();
        CaptureSnapshot? final = null;
        var stopped = false;
        var exitCode = 1;
        string? error = null;
        try
        {
            using var worker = StartWorker();
            try
            {
                var ready = await worker.StandardOutput.ReadLineAsync(lifetime.Token);
                if (ready != "ready") throw new IOException("Socket workload did not become ready.");
                phases.Add(await IdleAsync("idle-without-trace", lifetime.Token));
                using (var capture = new NetworkCapture(worker.Id, worker.StartTime.ToUniversalTime().ToFileTimeUtc(),
                           worker.StartTime.ToUniversalTime()))
                {
                    sessionName = capture.SessionName;
                    Console.WriteLine($"Session: {sessionName}");
                    capture.Start();
                    await capture.SettleAsync(lifetime.Token);
                    phases.Add(await IdleAsync("idle-with-trace", lifetime.Token, capture.ReadLoss));
                    foreach (var scenario in SocketWorkload.Scenarios)
                    {
                        var phase = await RunPhaseAsync(worker, capture, scenario, lifetime.Token);
                        phases.Add(phase);
                        Console.WriteLine(
                            $"{scenario.Name}: sent {phase.ObservedSent}, received {phase.ObservedReceived}, payload {phase.Workload!.PayloadSent}");
                    }

                    await worker.StandardInput.WriteLineAsync("stop");
                    await worker.WaitForExitAsync(lifetime.Token);
                    if (worker.ExitCode != 0) throw new IOException("Socket workload failed.");
                    final = await capture.CompleteAsync(lifetime.Token);
                }

                stopped = !TraceSessionExists(sessionName);
                exitCode = CapturePassed(stopped, final, phases) ? 0 : 1;
            }
            finally
            {
                await StopWorkerAsync(worker);
            }
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            Console.Error.WriteLine(error);
            if (sessionName is not null) stopped = !TraceSessionExists(sessionName);
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }

        await WriteReportAsync(report, elevated, sessionName, stopped, error, phases, final, exitCode == 0);
        return exitCode;
    }

    private static async Task<PhaseResult> RunPhaseAsync(Process worker, NetworkCapture capture,
        WorkloadScenario scenario, CancellationToken token)
    {
        var before = capture.Snapshot();
        var performance = PerformanceMark.Now();
        await worker.StandardInput.WriteLineAsync(scenario.Name);
        var resultLine = await worker.StandardOutput.ReadLineAsync(token)
                         ?? throw new IOException("Socket workload closed unexpectedly.");
        var workload = JsonSerializer.Deserialize<WorkloadResult>(resultLine)
                       ?? throw new IOException("Socket workload returned no result.");
        var (tcp, ipv6) = (scenario.Tcp, scenario.Ipv6);
        var after = await capture.DrainBytesAsync(before, tcp, ipv6, workload.PayloadSent, workload.PayloadReceived,
            token);
        var sent = NetworkCapture.Count(after, tcp, ipv6, true) - NetworkCapture.Count(before, tcp, ipv6, true);
        var received = NetworkCapture.Count(after, tcp, ipv6, false) - NetworkCapture.Count(before, tcp, ipv6, false);
        return new PhaseResult(scenario.Name, workload, sent, received,
            after.EventsLost - before.EventsLost, after.RealTimeBuffersLost - before.RealTimeBuffersLost,
            performance.Finish());
    }

    internal static bool CapturePassed(bool stopped, CaptureSnapshot final, IReadOnlyList<PhaseResult> phases)
    {
        var traffic = phases.Where(p => p.Workload is { Skipped: null })
            .Select(p => (Phase: p, Scenario: SocketWorkload.FindScenario(p.Scenario))).ToArray();
        return stopped && final.EventsLost == 0 && final.RealTimeBuffersLost == 0 && final.PayloadPidMismatches == 0 &&
               final.UnattributedWorkerEvents == 0 && final.UnsupportedWorkerEvents == 0 &&
               final.PayloadKindsChecked == 8 &&
               traffic.Length == SocketWorkload.Scenarios.Count &&
               traffic.All(p => p.Scenario is not null && p.Phase.ObservedSent == p.Phase.Workload!.PayloadSent &&
                                p.Phase.ObservedReceived == p.Phase.Workload.PayloadReceived) &&
               traffic.GroupBy(p => (p.Scenario!.Tcp, p.Scenario.Ipv6)).All(group =>
                   NetworkCapture.Count(final, group.Key.Tcp, group.Key.Ipv6, true) ==
                   group.Sum(p => p.Phase.Workload!.PayloadSent) &&
                   NetworkCapture.Count(final, group.Key.Tcp, group.Key.Ipv6, false) ==
                   group.Sum(p => p.Phase.Workload!.PayloadReceived));
    }

    private static async Task StopWorkerAsync(Process worker)
    {
        if (worker.HasExited) return;
        worker.Kill(true);
        await worker.WaitForExitAsync();
    }

    private static async Task WriteReportAsync(FileStream stream, bool elevated, string? sessionName, bool stopped,
        string? error, List<PhaseResult> phases, CaptureSnapshot? final, bool passed)
    {
        var report = new
        {
            SchemaVersion = 1,
            StartedFrom = "ETW prototype; not the production service",
            RecordedAtUtc = DateTimeOffset.UtcNow,
            Runtime = RuntimeInformation.FrameworkDescription,
            Windows = Environment.OSVersion.VersionString,
            TraceEventVersion = typeof(TraceEvent).Assembly.GetName().Version?.ToString(),
            Elevated = elevated,
            SessionName = sessionName,
            SessionStopped = stopped,
            Error = error,
            Phases = phases,
            Final = final,
            CapturePassed = passed,
            Limitations = new[]
            {
                "Controlled loopback workload only; no external link, VPN, retransmission or saturation proof.",
                "Rows belong only to the spawned worker; no production ownership authorization is implemented.",
                "CPU and allocations measure the collector process, excluding workload and kernel tracing cost.",
                "Per-phase observations wait up to ten seconds for known workload bytes; not throughput benchmarks.",
                "Byte equality is reported for comparison and is not asserted as a Windows accounting guarantee."
            }
        };
        await JsonSerializer.SerializeAsync(stream, report, JsonOptions);
        await stream.FlushAsync();
        Console.WriteLine($"Report: {stream.Name}");
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static Process StartWorker()
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("No executable path.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--worker");
        var process = Process.Start(start) ?? throw new IOException("Could not start socket workload.");
        process.StandardInput.AutoFlush = true;
        return process;
    }

    private static bool TraceSessionExists(string name)
    {
        return TraceEventSession.GetActiveSessionNames().Contains(name);
    }

    internal static async Task<PhaseResult> IdleAsync(string name, CancellationToken token,
        Func<TraceLoss>? readLoss = null)
    {
        var before = readLoss?.Invoke() ?? default;
        var mark = PerformanceMark.Now();
        await Task.Delay(TimeSpan.FromSeconds(3), token);
        var performance = mark.Finish();
        var after = readLoss?.Invoke() ?? default;
        return new PhaseResult(name, null, 0, 0, after.EventsLost - before.EventsLost,
            after.RealTimeBuffersLost - before.RealTimeBuffersLost, performance);
    }
}

internal sealed record PhaseResult(
    string Scenario,
    WorkloadResult? Workload,
    long ObservedSent,
    long ObservedReceived,
    long EventsLost,
    long RealTimeBuffersLost,
    PerformanceReading Performance);

internal sealed record PerformanceReading(
    double ElapsedSeconds,
    double CollectorCpuMilliseconds,
    long CollectorAllocatedBytes,
    long CollectorPrivateBytes);

internal sealed record PerformanceMark(long Timestamp, TimeSpan Cpu, long Allocations)
{
    internal static PerformanceMark Now()
    {
        using var process = Process.GetCurrentProcess();
        return new PerformanceMark(Stopwatch.GetTimestamp(), process.TotalProcessorTime, GC.GetTotalAllocatedBytes());
    }

    internal PerformanceReading Finish()
    {
        using var process = Process.GetCurrentProcess();
        return new PerformanceReading(Stopwatch.GetElapsedTime(Timestamp).TotalSeconds,
            (process.TotalProcessorTime - Cpu).TotalMilliseconds, GC.GetTotalAllocatedBytes() - Allocations,
            process.PrivateMemorySize64);
    }
}
