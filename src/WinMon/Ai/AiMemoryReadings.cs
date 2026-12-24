using System.Globalization;
using MonCore.Monitoring;
using WinMon.Controls;

namespace WinMon.Ai;

internal static class AiMemoryReadings
{
    internal static string? Capture(AiDataSources source, MonitorSample? sample, DateTimeOffset now, bool viewPaused)
    {
        if (sample is not { IsGap: false } || !AiCurrentReadings.IsFresh(sample, now)) return null;

        var resource = sample.Resources;
        var memoryPressure = source == AiDataSources.MemoryPressure;
        var lines = memoryPressure ? MemoryPressure(resource) : GpuMemory(sample);
        if (lines is null) return null;

        var heading = memoryPressure ? Strings.Memory : Strings.GPU;
        var observedAt = Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(sample.Timestamp));
        var header = viewPaused ? $"{heading}\n{observedAt}\n{Strings.AiReadingsWhilePaused}" : $"{heading}\n{observedAt}";
        return header + "\n" + string.Join("\n", lines);
    }

    private static string[]? MemoryPressure(ResourceSample resource)
    {
        var paging = resource.PagingReadsPerSecond is >= 0 and < double.PositiveInfinity
            ? resource.PagingReadsPerSecond : null;
        if (resource.AvailableMemoryBytes is null && resource.CommittedBytes is null &&
            resource.CommitLimitBytes is null && paging is null) return null;

        var commit = $"{Bytes(resource.CommittedBytes)} / {Bytes(resource.CommitLimitBytes)}";
        if (resource.GetCommitUtilizationPercent() is { } utilization)
            commit += $" ({Strings.Format(Strings.PercentOneDecimal, utilization)})";
        return
        [
            $"{Strings.DetailInUseTotal} · {Bytes(resource.UsedMemoryBytes)} / {Bytes(resource.TotalMemoryBytes)}",
            $"{Strings.DetailAvailable} · {Bytes(resource.AvailableMemoryBytes)}",
            $"{Strings.DetailCommittedLimit} · {commit}",
            $"{Strings.DetailPagingReads} · {paging?.ToString("0.0", CultureInfo.InvariantCulture) ?? Strings.Unavailable}"
        ];
    }

    private static string[]? GpuMemory(MonitorSample sample)
    {
        var resource = sample.Resources;
        if (resource.GpuMemoryUsedBytes is null && resource.GpuMemoryTotalBytes is null &&
            resource.GpuSharedMemoryUsedBytes is null) return null;
        return
        [
            $"{Strings.DetailAdapterName} · {Label(resource.GpuName)}",
            $"{Strings.DetailBusiestEngine} · {Label(resource.GpuEngine)}",
            $"{Strings.DetailDedicatedMemory} · {Bytes(resource.GpuMemoryUsedBytes)} / {Bytes(resource.GpuMemoryTotalBytes)}",
            $"{Strings.DetailSharedMemory} · {Bytes(resource.GpuSharedMemoryUsedBytes)}",
            .. TopGpuMemory(sample)
        ];
    }

    private static string[] TopGpuMemory(MonitorSample sample)
    {
        var processes = ProcessRanking.Rank([sample], sort: ProcessSort.GpuMemory).Processes
            .Where(process => process.GpuMemoryBytes > 0).Take(AiSkillData.Top)
            .Select(process => $"{AiSkillData.PublicName(AiSkillData.ProcessName(process))} · " +
                               $"{Strings.GpuMemory}: {Bytes(process.GpuMemoryBytes)}").ToArray();
        return processes.Length == 0 ? [] :
        [
            $"{Strings.ProcessesTab} · {Strings.Format(Strings.ActivityTopCountFormat, AiSkillData.Top)} · " +
            Strings.Format(Strings.RankedByMetric, Strings.GpuMemory),
            .. processes
        ];
    }

    private static string Bytes(ulong? value) => value is { } bytes ? UsageText.Bytes(bytes) : Strings.Unavailable;

    private static string Label(string value) =>
        string.IsNullOrWhiteSpace(value) ? Strings.Unavailable : AiSkillData.PublicName(value);
}
