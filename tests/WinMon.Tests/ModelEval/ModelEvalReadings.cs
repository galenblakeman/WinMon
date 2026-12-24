using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Ai;

namespace WinMon.Tests.ModelEval;

/// <summary>A read a model could make, with the text WinMon would return for it.</summary>
internal sealed record ModelEvalReading(string Arguments, string Text)
{
    /// <summary>WinMon collects this one itself, because local models are not offered its start and end.</summary>
    internal bool AlwaysDirect { get; init; }
}

/// <summary>Readings for a made-up PC, written by the app's own formatters so the text matches what models receive.</summary>
internal static class ModelEvalReadings
{
    private const ulong GiB = 1UL << 30;
    private const double MiB = 1 << 20;

    // Readings show local time, so a local clock keeps their text the same on every machine.
    internal static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 18, 14, 0, 0, DateTimeKind.Local));

    internal static async Task<IReadOnlyDictionary<string, ModelEvalReading>> CreateAsync()
    {
        var live = Live();
        var health = live with { Resources = live.Resources with { CpuPerformanceLimitPercent = 82 } };
        var partial = new MonitorSample(Now, 37.5, [], 0)
        {
            Resources = new() { UsedMemoryBytes = 12 * GiB, TotalMemoryBytes = 16 * GiB, AvailableMemoryBytes = 4 * GiB }
        };
        return new Dictionary<string, ModelEvalReading>
        {
            ["live_cpu"] = Read("live_performance", AiSkillData.LivePerformance(live, Now, false, AiSkillMetric.Cpu)),
            ["live_memory"] = new("""{"scope":"live_performance","metric":"memory"}""",
                Required(AiSkillData.LivePerformance(live, Now, false, AiSkillMetric.Memory))),
            ["current"] = Read("current_readings", AiCurrentReadings.Capture(live, Now, false)?.ToDisplayText()),
            ["current_partial"] = Read("current_readings", AiCurrentReadings.Capture(partial, Now, false)?.ToDisplayText()),
            ["health"] = Read("system_health", AiSystemHealth.Capture(health, Now, Cpu(91), true, false)),
            ["health_partial"] = Read("system_health", AiSystemHealth.Capture(
                live with { Resources = live.Resources with { GpuThermals = [], GpuGraphicsClockMhz = null } }, Now, null, false, false)),
            ["capacity"] = Read("disk_capacity", AiDiskCapacity.Format(
            [
                new(@"C:\", (long)(476 * GiB), (long)(19 * GiB)), new(@"D:\", (long)(1862 * GiB), (long)(1210 * GiB)), new(@"E:\", null, null)
            ], Now)),
            ["memory"] = Read("memory_pressure", AiMemoryReadings.Capture(AiDataSources.MemoryPressure, live, Now, false)),
            ["memory_partial"] = Read("memory_pressure", AiMemoryReadings.Capture(AiDataSources.MemoryPressure, partial, Now, false)),
            ["gpu_memory"] = Read("gpu_memory", AiMemoryReadings.Capture(AiDataSources.GpuMemory, live, Now, false)),
            ["crashes"] = Read("app_crashes", await CrashesAsync(null, IncidentEventCoverageStatus.Complete,
                Crash("Renderbox.exe", -2, "render-core.dll"), Crash("Renderbox.exe", -5, "render-core.dll"),
                Crash("Renderbox.exe", -9, "render-core.dll"), Crash("Chatterly.exe", -7, "voice.dll"))),
            ["crashes_named"] = new("""{"scope":"app_crashes","application":"Renderbox"}""",
                Required(await CrashesAsync("Renderbox", IncidentEventCoverageStatus.Complete,
                    Crash("Renderbox.exe", -2, "render-core.dll"), Crash("Renderbox.exe", -5, "render-core.dll"),
                    Crash("Renderbox.exe", -9, null) with { CrashSignature = new(CrashKind.Hang, "Renderbox.exe", "4.2.1") }))),
            ["crashes_none"] = Read("app_crashes", await CrashesAsync(null, IncidentEventCoverageStatus.Complete)),
            ["network"] = Read("network_reliability", AiNetworkReliability.Capture(null, Probes(), Now.AddMinutes(-15), Now)),
            ["process_history"] = new("""{"scope":"process_history","application":"Renderbox.exe"}""",
                AiProcessHistory.Capture(new(AiDataSources.ProcessHistory, Application: "Renderbox.exe"),
                    Now.AddMinutes(-10), Now, RenderboxHistory())),
            ["process_history_none"] = new("""{"scope":"process_history","application":"FakeProcess123.exe"}""",
                AiProcessHistory.Capture(new(AiDataSources.ProcessHistory, Application: "FakeProcess123.exe"),
                    Now.AddMinutes(-10), Now, RenderboxHistory())),
            ["cpu_history"] = new("""{"scope":"history","window_minutes":60,"metric":"cpu"}""", Required((await AiHistorySkill.CaptureAsync(
                null, Now, TimeZoneInfo.Local, CpuHistory(), Trends(CpuHistory()), lookbackMinutes: 60)).Context)),
            ["detailed"] = new("""{"scope":"detailed_history","start":"2026-12-18T13:40:00","end":"2026-12-18T13:41:00"}""",
                Required(AiDetailedHistory.Capture([live with { Timestamp = Now.AddMinutes(-20), IntervalSeconds = 1 }],
                    Now.AddMinutes(-20), Now.AddMinutes(-19)).Context)) { AlwaysDirect = true },
            ["hardware"] = Read("hardware_info", AiHardwareSkill.Format(Hardware())),
            ["events"] = Read("system_events", AiSystemEvents.Format(new(
            [
                Event("Microsoft-Windows-Kernel-Power", 41, -6), Event("stornvme", 129, -3), Event("stornvme", 129, -4),
                Event("Microsoft-Windows-WindowsUpdateClient", 19, -11)
            ], [new("System", IncidentEventCoverageStatus.Complete)], false), Now.AddHours(-24), Now)),
            ["usage"] = new("""{"scope":"app_usage","metric":"cpu","usage_period":"yesterday"}""", Required(Usage()))
        };
    }

    private static ModelEvalReading Read(string scope, string? text) => new($$"""{"scope":"{{scope}}"}""", Required(text));

    private static string Required(string? text) => text ?? throw new InvalidOperationException("A made-up reading has no text.");

    private static MonitorSample Live() => new(Now, 63.4,
    [
        Process(4120, "Renderbox", 41.2, 2_900) with { GpuMemoryBytes = (ulong)(6.4 * GiB) },
        Process(5216, "Chatterly", 8.6, 6_350) with { GpuMemoryBytes = (ulong)(0.7 * GiB) }, Process(6032, "Syncwell", 4.3, 410),
        Process(7744, "Notewise", 1.1, 1_280), Process(8128, "BrightShell", 0.7, 96)
    ], 0)
    {
        IntervalSeconds = 1,
        Resources = new()
        {
            UsedMemoryBytes = (ulong)(21.5 * GiB), TotalMemoryBytes = 32 * GiB, AvailableMemoryBytes = (ulong)(10.5 * GiB),
            CommittedBytes = 33 * GiB, CommitLimitBytes = 40 * GiB, PagingReadsPerSecond = 212.4,
            DiskName = "C:", DiskActivePercent = 18.7, DiskReadBytesPerSecond = 6.4 * MiB, DiskWriteBytesPerSecond = 2.1 * MiB,
            DiskResponseSeconds = 0.0042, DiskQueueLength = 0.3,
            SecondaryDiskName = "D:", SecondaryDiskActivePercent = 97.3, SecondaryDiskReadBytesPerSecond = 0,
            SecondaryDiskWriteBytesPerSecond = 88.5 * MiB, SecondaryDiskResponseSeconds = 0.0386, SecondaryDiskQueueLength = 4.8,
            ReceiveBytesPerSecond = 1843 * 1024, SendBytesPerSecond = 76 * 1024,
            GpuId = "gpu-1", GpuName = "Example GX 700", GpuEngine = "3D", GpuPercent = 34.9, GpuGraphicsClockMhz = 2310,
            GpuMemoryUsedBytes = (ulong)(9.2 * GiB), GpuMemoryTotalBytes = 12 * GiB, GpuSharedMemoryUsedBytes = GiB / 2,
            GpuThermals = [new("gpu-1", "Example GX 700", 67, 1480, null, 88, 95)]
        }
    };

    private static ProcessUsage Process(int pid, string name, double cpu, double memoryMiB) =>
        new(pid, pid * 1000L, name, cpu, (ulong)(memoryMiB * MiB));

    private static CpuTemperatureReading Cpu(double celsius) =>
        new(Guid.Empty, "cpu", "CPU", "package", "Package", celsius, "fixture");

    private static Task<string?> CrashesAsync(string? application, IncidentEventCoverageStatus status, params IncidentEvent[] events) =>
        AiAppCrashes.ReadAsync(Now.AddHours(-24), Now, CancellationToken.None,
            (_, _, _) => new(events, new("Application", status), false, Now.AddDays(-2)), application);

    private static IncidentEvent Crash(string app, int hours, string? module) =>
        new(Now.AddHours(hours), "Application Error", 1000, IncidentEventLevel.Error, "", 1,
            CrashSignature: new(CrashKind.Crash, app, "4.2.1", module, "4.2.0", 0xC0000005, 1));

    private static IncidentEvent Event(string provider, int id, int hours) =>
        new(Now.AddHours(hours), provider, id, IncidentEventLevel.Warning, "");

    private static MonitorSample[] Probes() => Enumerable.Range(0, 20).Select(index =>
        new MonitorSample(Now.AddSeconds(-300 + index * 5), 10, [], 0)
        {
            IntervalSeconds = 5,
            Resources = new()
            {
                NetworkProbe = index % 5 == 4
                    ? new("gateway.example", NetworkProbeOutcome.Timeout, null)
                    : new("gateway.example", NetworkProbeOutcome.Reply, index == 7 ? 184 : 22)
            }
        }).ToArray();

    private static MonitorSample[] RenderboxHistory() => Enumerable.Range(0, 60).Select(index =>
        new MonitorSample(Now.AddSeconds(-600 + index * 10), 50,
            [Process(4120, "Renderbox.exe", index == 30 ? 78.6 : 12.5, 2_900)], 0) { IntervalSeconds = 10 }).ToArray();

    private static MonitorSample[] CpuHistory() => Enumerable.Range(0, 720).Select(index =>
        new MonitorSample(Now.AddSeconds(-3600 + index * 5), index == 240 ? 96.8 : 14.2,
            [Process(4120, "Renderbox.exe", index == 240 ? 83.1 : 3.4, 2_900)], 0) { IntervalSeconds = 5 }).ToArray();

    private static ResourceTrendArchive Trends(MonitorSample[] samples)
    {
        var archive = new ResourceTrendArchive();
        foreach (var sample in samples) archive.Add(sample);
        return archive;
    }

    private static string? Usage()
    {
        var archive = new UsageArchive(TimeZoneInfo.Local);
        for (var minute = 0; minute < 120; minute++)
            archive.Add(new MonitorSample(Now.AddDays(-1).AddMinutes(minute), 40,
                [Process(4120, "Renderbox", 25, 2_900), Process(5216, "Chatterly", 10, 6_350), Process(6032, "Syncwell", 5, 410)], 0)
                { IntervalSeconds = 60, IntervalCpuTicks = 60 * TimeSpan.TicksPerSecond });
        return AiSkillData.AppUsage(new UsageLedger(Now), Now, archive, Now, AiSkillMetric.Cpu, AiUsagePeriod.Yesterday);
    }

    private static HardwareInventorySnapshot Hardware() => new(1, Now, Now, "partial", true, false,
        new("ok", false, [], new(["Example Ember 9 790"], 12, 24, [])),
        new("ok", false, [], new([new("Example Boards", "Atlas B7", "1", null)])),
        new("ok", false, [], new(32 * GiB, null, null, null, [])),
        new("unavailable", false, [], null),
        new("ok", false, [], new([new(0, "Example Swift SSD", null, 1024 * GiB, 4, 17, null, ["C:"])])),
        new("ok", false, [], new([])),
        new("ok", false, [], new([new("", "Example 2.5G Ethernet", null, null, null, null, null, null)])));
}
