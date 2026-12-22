using System.Globalization;
using MonCore.Monitoring;

namespace WinMon.Ai;

internal sealed record AiDiskReadings(string Name, double? ActivePercent, double? ReadBytesPerSecond,
    double? WriteBytesPerSecond, double? CombinedBytesPerSecond, double? QueueLength, double? LatencyMilliseconds);

internal sealed record AiCurrentReadings(DateTimeOffset ObservedAt, bool ViewPaused, double? CpuPercent,
    ulong? UsedMemoryBytes, ulong? TotalMemoryBytes, double? DiskActivePercent,
    double? ReceiveBytesPerSecond, double? SendBytesPerSecond, double? GpuPercent,
    string GpuId, string GpuName, string GpuEngine, IReadOnlyList<AiDiskReadings> Disks)
{
    private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(3);

    internal static AiCurrentReadings? Capture(MonitorSample? sample, DateTimeOffset now, bool viewPaused)
    {
        if (sample is null || !IsFresh(sample, now)) return null;
        var resources = sample.Resources;
        var snapshot = new AiCurrentReadings(sample.Timestamp, viewPaused,
            sample.IsGap ? null : Percent(sample.TotalCpuPercent),
            resources.UsedMemoryBytes, resources.TotalMemoryBytes is > 0 ? resources.TotalMemoryBytes : null,
            Percent(resources.DiskActivePercent), Rate(resources.ReceiveBytesPerSecond),
            Rate(resources.SendBytesPerSecond), Percent(resources.GpuPercent),
            resources.GpuId, resources.GpuName, resources.GpuEngine,
            CaptureDisks(resources));
        return snapshot.HasValues ? snapshot : null;
    }

    internal static bool IsFresh(MonitorSample sample, DateTimeOffset now) =>
        now >= sample.Timestamp && now - sample.Timestamp <= Freshness;

    private bool HasValues => CpuPercent.HasValue || UsedMemoryBytes.HasValue || TotalMemoryBytes.HasValue ||
                              DiskActivePercent.HasValue || ReceiveBytesPerSecond.HasValue ||
                              SendBytesPerSecond.HasValue || GpuPercent.HasValue || Disks.Count > 0;

    private static AiDiskReadings[] CaptureDisks(ResourceSample resources)
    {
        var primary = Disk(resources.DiskName, resources.DiskActivePercent, resources.DiskReadBytesPerSecond,
            resources.DiskWriteBytesPerSecond, resources.DiskBytesPerSecond, resources.DiskQueueLength,
            resources.DiskResponseSeconds);
        var secondary = Disk(resources.SecondaryDiskName, resources.SecondaryDiskActivePercent,
            resources.SecondaryDiskReadBytesPerSecond, resources.SecondaryDiskWriteBytesPerSecond,
            resources.SecondaryDiskBytesPerSecond, resources.SecondaryDiskQueueLength,
            resources.SecondaryDiskResponseSeconds);
        return [.. new[] { primary, secondary }.OfType<AiDiskReadings>()];
    }

    private static AiDiskReadings? Disk(string name, double? active, double? read, double? write, double? combined,
        double? queue, double? responseSeconds)
    {
        active = Percent(active);
        read = Rate(read);
        write = Rate(write);
        combined = Rate(combined) ?? (read.HasValue && write.HasValue ? read + write : null);
        queue = Rate(queue);
        var latency = Rate(responseSeconds) * 1000;
        return name.Length > 0 || active.HasValue || read.HasValue || write.HasValue || combined.HasValue ||
               queue.HasValue || latency.HasValue
            ? new(name, active, read, write, combined, queue, latency) : null;
    }

    private static double? Percent(double? value) => value is >= 0 and <= 100 ? value : null;
    private static double? Rate(double? value) => value is >= 0 and < double.PositiveInfinity ? value : null;

    internal string ToDisplayText()
    {
        var at = ObservedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
        string?[] lines =
        [
            Strings.Format(Strings.AiReadingsAt, at),
            ViewPaused ? Strings.AiReadingsWhilePaused : null,
            $"{Strings.CPU} · {Value(CpuPercent, "%")}",
            $"{Strings.Memory} · {Memory(UsedMemoryBytes)} / {Memory(TotalMemoryBytes)}",
            .. Disks.Select(DiskText),
            $"{Strings.AiReadingsNetwork} · ↓ {Network(ReceiveBytesPerSecond)}  ↑ {Network(SendBytesPerSecond)}",
            $"{Strings.AiReadingsGpuEngine} · {Device(GpuName, GpuId)} · {Value(GpuPercent, "%")} · {Device(GpuEngine, null)}"
        ];
        return string.Join("\n", lines.OfType<string>());
    }

    private static string Memory(ulong? bytes) => Value(bytes / (double)(1L << 30), " GiB");
    private static string Network(double? bytesPerSecond) => Value(bytesPerSecond / 1024, " KiB/s");
    private static string DiskText(AiDiskReadings disk) =>
        $"{Device(disk.Name, Strings.AiReadingsDiskActivity)} · {Strings.ActivityActive} {Value(disk.ActivePercent, "%")} · " +
        $"{Strings.DetailRead} {RateText(disk.ReadBytesPerSecond)} · {Strings.DetailWrite} {RateText(disk.WriteBytesPerSecond)} · " +
        $"{Strings.ActivityTotal} {RateText(disk.CombinedBytesPerSecond)}";
    private static string RateText(double? bytesPerSecond) => Value(bytesPerSecond / (1 << 20), " MiB/s");
    private static string Device(string? name, string? fallback) => string.IsNullOrWhiteSpace(name)
        ? fallback ?? Strings.Unavailable : name;
    private static string Value(double? value, string unit) => value is { } number
        ? number.ToString("0.#", CultureInfo.InvariantCulture) + unit
        : Strings.Unavailable;
}
