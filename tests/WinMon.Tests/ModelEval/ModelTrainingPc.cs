using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Ai;

namespace WinMon.Tests.ModelEval;

/// <summary>A random made-up PC for training rows. Its names never appear in the test set's PC, <see cref="ModelEvalReadings"/>.</summary>
internal sealed class ModelTrainingPc
{
    private const ulong GiB = 1UL << 30;
    private const double MiB = 1 << 20;
    internal static readonly string[] AppNames =
    [
        "Pixelforge", "Tunebox", "Mailhawk", "Driftline", "Codeharbor", "Framewell", "Gridlock", "Vaultkeep", "Streamlet", "Papertrail",
        "Orbitcam", "Quillpad", "Meshworks", "Pingpost", "Castellan", "Loomcast", "Bitmason", "Skylark", "Taskmill", "Inkwell",
        "Rivulet", "Snapdeck", "Warpdrive", "Zephyr", "Hexbuild", "Marlin", "Nightowl", "Copperfield", "Echoroom", "Fernlight"
    ];
    private static readonly string[] Modules = ["core.dll", "ui-host.dll", "gfxpipe.dll", "netlayer.dll", "plugins.dll", "audioeng.dll"];
    private readonly Random _random;
    private readonly MonitorSample _live;
    private readonly string _version;

    internal ModelTrainingPc(Random random)
    {
        _random = random;
        Now = new(new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Local).AddDays(random.Next(300)).AddMinutes(random.Next(9 * 60, 23 * 60)));
        Apps = random.GetItems(AppNames, 12).Distinct().Take(5).ToArray();
        while (Apps.Length < 5) Apps = Apps.Append(random.GetItems(AppNames, 1)[0]).Distinct().ToArray();
        Pids = Apps.Select(_ => random.Next(500, 7000) * 4).ToArray();
        var cpu = random.NextDouble() * 70 + 6;
        var processes = Apps.Select((name, index) =>
        {
            var share = Math.Round(cpu * Math.Pow(0.42, index) * (0.75 + random.NextDouble() * 0.2), 1);
            return new ProcessUsage(Pids[index], Pids[index] * 1000L, name, share, (ulong)(Math.Exp(random.NextDouble() * 4.6 + 4.2) * MiB));
        }).ToArray();
        Total = random.GetItems<ulong>([8, 16, 24, 32, 48, 64], 1)[0] * GiB;
        var used = (ulong)(Total * (0.3 + random.NextDouble() * 0.6));
        CpuTemperature = random.Next(42, 99);
        Gpu = $"Sample {random.GetItems(["RT", "VX", "Arcline"], 1)[0]} {random.Next(20, 99) * 10}";
        _version = $"{random.Next(1, 30)}.{random.Next(10)}.{random.Next(10)}";
        var gpuMemory = random.GetItems<ulong>([4, 6, 8, 10, 12, 16, 20, 24], 1)[0] * GiB;
        var warning = random.Next(84, 96);
        _live = new MonitorSample(Now, Math.Round(Math.Min(99, processes.Sum(process => process.CpuPercent) + random.NextDouble() * 8), 1), processes, 0)
        {
            IntervalSeconds = 1,
            Resources = new()
            {
                UsedMemoryBytes = used, TotalMemoryBytes = Total, AvailableMemoryBytes = Total - used,
                CommittedBytes = used + (ulong)(Total * random.NextDouble() * 0.3), CommitLimitBytes = Total + Total / 4,
                PagingReadsPerSecond = Math.Round(random.NextDouble() * 400, 1),
                DiskName = "C:", DiskActivePercent = Tenth(100), DiskReadBytesPerSecond = Tenth(300) * MiB, DiskWriteBytesPerSecond = Tenth(200) * MiB,
                DiskResponseSeconds = Tenth(60) / 1000, DiskQueueLength = Tenth(6),
                SecondaryDiskName = "D:", SecondaryDiskActivePercent = Tenth(100),
                SecondaryDiskReadBytesPerSecond = random.Next(4) == 0 ? 0 : Tenth(300) * MiB, SecondaryDiskWriteBytesPerSecond = Tenth(200) * MiB,
                SecondaryDiskResponseSeconds = Tenth(60) / 1000, SecondaryDiskQueueLength = Tenth(6),
                ReceiveBytesPerSecond = random.Next(1, 9000) * 1024, SendBytesPerSecond = random.Next(1, 1500) * 1024,
                GpuId = "gpu-1", GpuName = Gpu, GpuEngine = "3D", GpuPercent = Tenth(100), GpuGraphicsClockMhz = random.Next(300, 2900),
                CpuPerformanceLimitPercent = random.Next(3) == 0 ? 100 : random.Next(55, 99), GpuMemoryTotalBytes = gpuMemory, GpuMemoryUsedBytes = (ulong)(gpuMemory * (0.05 + random.NextDouble() * 0.93)),
                GpuSharedMemoryUsedBytes = (ulong)(random.Next(60, 900) * MiB),
                GpuThermals = [new("gpu-1", Gpu, random.Next(35, 92), random.Next(600, 3000), null, warning, warning + random.Next(4, 12))]
            }
        };
        // The app using the most video memory is not always the busiest one.
        double[] held = [0.55, 0.2, 0.08];
        random.Shuffle(held);
        _live = _live with
        {
            Processes = processes.Select((process, index) => index < held.Length
                ? process with { GpuMemoryBytes = (ulong)(_live.Resources.GpuMemoryUsedBytes!.Value * held[index]) } : process).ToArray()
        };
    }

    internal DateTimeOffset Now { get; }
    internal string[] Apps { get; }
    internal int[] Pids { get; }
    internal ulong Total { get; }
    internal int CpuTemperature { get; }
    internal string Gpu { get; }
    /// <summary>Gigabytes the question asks about.</summary>
    internal int Size { get; init; }
    /// <summary>Free bytes on C: and D: in the last capacity reading.</summary>
    internal double[] Free { get; private set; } = [];

    private double Tenth(double maximum) => Math.Round(_random.NextDouble() * maximum, 1) + 0.1;

    internal async Task<ModelEvalReading> ReadAsync(string name) => name switch
    {
        "live_cpu" => Read("""{"scope":"live_performance"}""", AiSkillData.LivePerformance(_live, Now, false, AiSkillMetric.Cpu)),
        "live_memory" => Read("""{"scope":"live_performance","metric":"memory"}""", AiSkillData.LivePerformance(_live, Now, false, AiSkillMetric.Memory)),
        "current" => Read("""{"scope":"current_readings"}""", AiCurrentReadings.Capture(_live, Now, false)?.ToDisplayText()),
        "current_partial" => Read("""{"scope":"current_readings"}""", AiCurrentReadings.Capture(Partial(), Now, false)?.ToDisplayText()),
        "health" => Read("""{"scope":"system_health"}""", AiSystemHealth.Capture(_live, Now,
            new(Guid.Empty, "cpu", "CPU", "package", "Package", CpuTemperature, "fixture"), true, false)),
        "health_partial" => Read("""{"scope":"system_health"}""", AiSystemHealth.Capture(
            _live with { Resources = _live.Resources with { GpuThermals = [], GpuGraphicsClockMhz = null } }, Now, null, false, false)),
        "capacity" => Read("""{"scope":"disk_capacity"}""", Capacity()),
        "memory" => Read("""{"scope":"memory_pressure"}""", AiMemoryReadings.Capture(AiDataSources.MemoryPressure, _live, Now, false)),
        "memory_partial" => Read("""{"scope":"memory_pressure"}""", AiMemoryReadings.Capture(AiDataSources.MemoryPressure, Partial(), Now, false)),
        "gpu_memory" => Read("""{"scope":"gpu_memory"}""", AiMemoryReadings.Capture(AiDataSources.GpuMemory, _live, Now, false)),
        "crashes" => Read("""{"scope":"app_crashes"}""", await CrashesAsync(null, Repeat(Apps[0], _random.Next(3, 9)).Concat(Repeat(Apps[1], _random.Next(1, 3))).ToArray())),
        "crashes_named" => Read($$"""{"scope":"app_crashes","application":"{{Apps[0]}}"}""", await CrashesAsync(Apps[0], Repeat(Apps[0], _random.Next(1, 5)))),
        "crashes_none" => Read("""{"scope":"app_crashes"}""", await CrashesAsync(null)),
        "network" => Read("""{"scope":"network_reliability"}""", AiNetworkReliability.Capture(null, Probes(_random.Next(0, 9)), Now.AddMinutes(-15), Now)),
        "process_history" => ProcessHistory(Apps[0]),
        "process_history_none" => ProcessHistory(Apps[4]),
        "cpu_history" => Read("""{"scope":"history","window_minutes":60,"metric":"cpu"}""", await CpuHistoryAsync()),
        "hardware" => Read("""{"scope":"hardware_info"}""", AiHardwareSkill.Format(Hardware())),
        "events" => Read("""{"scope":"system_events"}""", AiSystemEvents.Format(new(
        [
            .. Enumerable.Range(0, _random.Next(1, 4)).Select(_ => Event("Microsoft-Windows-Kernel-Power", 41)), .. Enumerable.Range(0, _random.Next(1, 6)).Select(_ => Event("stornvme", 129)),
            Event("Microsoft-Windows-WindowsUpdateClient", 19)
        ], [new("System", IncidentEventCoverageStatus.Complete)], false), Now.AddHours(-24), Now)),
        "usage" => Read("""{"scope":"app_usage","metric":"cpu","usage_period":"yesterday"}""", Usage()),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    private static ModelEvalReading Read(string arguments, string? text) =>
        new(arguments, text ?? throw new InvalidOperationException($"No text for {arguments}."));

    private MonitorSample Partial() => new(Now, _live.TotalCpuPercent, [], 0)
    {
        Resources = new()
        {
            UsedMemoryBytes = _live.Resources.UsedMemoryBytes, TotalMemoryBytes = Total, AvailableMemoryBytes = _live.Resources.AvailableMemoryBytes
        }
    };

    private string? Capacity()
    {
        long[] sizes = [_random.Next(230, 960) * (long)GiB, _random.Next(900, 3800) * (long)GiB];
        long[] free = [(long)(sizes[0] * (0.02 + _random.NextDouble() * 0.5)), (long)(sizes[1] * (0.05 + _random.NextDouble() * 0.8))];
        Free = free.Select(bytes => (double)bytes).ToArray();
        return AiDiskCapacity.Format([new(@"C:\", sizes[0], free[0]), new(@"D:\", sizes[1], free[1]), new(@"F:\", null, null)], Now);
    }

    private IncidentEvent[] Repeat(string app, int count)
    {
        var module = _random.GetItems(Modules, 1)[0];
        return Enumerable.Range(0, count).Select(_ => Crash(app, module)).ToArray();
    }

    private IncidentEvent Crash(string app, string module) =>
        new(Now.AddMinutes(-_random.Next(5, 1400)), "Application Error", 1000, IncidentEventLevel.Error, "", 1,
            CrashSignature: new(CrashKind.Crash, app + ".exe", _version, module, _version, _random.GetItems<uint>([0xC0000005, 0xC0000409, 0xC0000374, 0xE0434352], 1)[0], 1));

    private Task<string?> CrashesAsync(string? application, params IncidentEvent[] events) =>
        AiAppCrashes.ReadAsync(Now.AddHours(-24), Now, CancellationToken.None,
            (_, _, _) => new(events, new("Application", IncidentEventCoverageStatus.Complete), false, Now.AddDays(-2)), application);

    private IncidentEvent Event(string provider, int id) => new(Now.AddMinutes(-_random.Next(5, 1400)), provider, id, IncidentEventLevel.Warning, "");

    private MonitorSample[] Probes(int timeouts)
    {
        var typical = _random.Next(8, 90);
        return Enumerable.Range(0, 40).Select(index => new MonitorSample(Now.AddSeconds(-300 + index * 5), 10, [], 0)
        {
            IntervalSeconds = 5,
            Resources = new()
            {
                NetworkProbe = index < timeouts ? new("gateway.example", NetworkProbeOutcome.Timeout, null)
                    : new("gateway.example", NetworkProbeOutcome.Reply, index == 20 ? typical * 4 : typical)
            }
        }).ToArray();
    }

    private ModelEvalReading ProcessHistory(string app)
    {
        var (quiet, busy, at) = (Tenth(15), 30 + Tenth(60), _random.Next(5, 55));
        var samples = Enumerable.Range(0, 60).Select(index => new MonitorSample(Now.AddSeconds(-600 + index * 10), 50,
            [new ProcessUsage(Pids[0], Pids[0] * 1000L, Apps[0] + ".exe", index == at ? busy : quiet, _live.Processes[0].WorkingSetBytes)], 0)
            { IntervalSeconds = 10 }).ToArray();
        return Read($$"""{"scope":"process_history","application":"{{app}}.exe"}""", AiProcessHistory.Capture(
            new(AiDataSources.ProcessHistory, Application: app + ".exe"), Now.AddMinutes(-10), Now, samples));
    }

    private async Task<string?> CpuHistoryAsync()
    {
        var (quiet, busy, at) = (Tenth(25), 60 + Tenth(38), _random.Next(5, 55) * 12);
        var archive = new ResourceTrendArchive();
        var samples = Enumerable.Range(0, 720).Select(index => new MonitorSample(Now.AddSeconds(-3600 + index * 5), index == at ? busy : quiet,
            [new ProcessUsage(Pids[0], Pids[0] * 1000L, Apps[0] + ".exe", Math.Round((index == at ? busy : quiet) * 0.8, 1), GiB)], 0)
            { IntervalSeconds = 5 }).ToArray();
        foreach (var sample in samples) archive.Add(sample);
        return (await AiHistorySkill.CaptureAsync(null, Now, TimeZoneInfo.Local, samples, archive, lookbackMinutes: 60)).Context;
    }

    private string? Usage()
    {
        var archive = new UsageArchive(TimeZoneInfo.Local);
        var start = new DateTimeOffset(Now.LocalDateTime.Date.AddDays(-1).AddHours(10));
        double[] shares = [_random.Next(30, 60), _random.Next(12, 25), _random.Next(2, 9)];
        for (var minute = 0; minute < 100; minute++)
            archive.Add(new MonitorSample(start.AddMinutes(minute), 90,
                shares.Select((share, index) => new ProcessUsage(Pids[index], Pids[index] * 1000L, Apps[index], share, GiB)).ToArray(), 0)
                { IntervalSeconds = 60, IntervalCpuTicks = 60 * TimeSpan.TicksPerSecond });
        return AiSkillData.AppUsage(new UsageLedger(Now), Now, archive, Now, AiSkillMetric.Cpu, AiUsagePeriod.Yesterday);
    }

    private HardwareInventorySnapshot Hardware()
    {
        var cores = _random.GetItems([4, 6, 8, 10, 14, 16], 1)[0];
        return new(1, Now, Now, "partial", true, false,
            new("ok", false, [], new([$"Sample Core {_random.Next(3, 10) * 100}X"], cores, (uint)cores * 2, [])),
            new("ok", false, [], new([new("Sample Works", $"Ridge Z{_random.Next(20, 90)}", "2", null)])),
            new("ok", false, [], new(Total, null, null, null, [])),
            new("unavailable", false, [], null),
            new("ok", false, [], new([new(0, "Sample Nova SSD", null, (ulong)_random.Next(1, 5) * 512 * GiB, 4, 17, null, ["C:"])])),
            new("ok", false, [], new([])),
            new("ok", false, [], new([new("", "Sample Gigabit Ethernet", null, null, null, null, null, null)])));
    }
}
