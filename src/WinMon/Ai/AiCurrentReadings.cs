using System.Globalization;
using MonCore.Monitoring;

namespace WinMon.Ai;

internal sealed record AiCurrentReadings(DateTimeOffset ObservedAt, bool ViewPaused, double? CpuPercent,
    ulong? UsedMemoryBytes, ulong? TotalMemoryBytes, double? DiskActivePercent,
    double? ReceiveBytesPerSecond, double? SendBytesPerSecond, double? GpuPercent)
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
            Rate(resources.SendBytesPerSecond), Percent(resources.GpuPercent));
        return snapshot.HasValues ? snapshot : null;
    }

    internal static bool IsFresh(MonitorSample sample, DateTimeOffset now) =>
        now >= sample.Timestamp && now - sample.Timestamp <= Freshness;

    private bool HasValues => CpuPercent.HasValue || UsedMemoryBytes.HasValue || TotalMemoryBytes.HasValue ||
                              DiskActivePercent.HasValue || ReceiveBytesPerSecond.HasValue ||
                              SendBytesPerSecond.HasValue || GpuPercent.HasValue;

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
            $"{Strings.AiReadingsDiskActivity} · {Value(DiskActivePercent, "%")}",
            $"{Strings.AiReadingsNetwork} · ↓ {Network(ReceiveBytesPerSecond)}  ↑ {Network(SendBytesPerSecond)}",
            $"{Strings.AiReadingsGpuEngine} · {Value(GpuPercent, "%")}"
        ];
        return string.Join("\n", lines.OfType<string>());
    }

    private static string Memory(ulong? bytes) => Value(bytes / (double)(1L << 30), " GiB");
    private static string Network(double? bytesPerSecond) => Value(bytesPerSecond / 1024, " KiB/s");
    private static string Value(double? value, string unit) => value is { } number
        ? number.ToString("0.#", CultureInfo.InvariantCulture) + unit
        : Strings.Unavailable;
}
