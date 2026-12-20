using System.IO;
using System.Text.RegularExpressions;
using WinMon.Controls;

namespace WinMon.Ai;

internal static partial class AiDiskCapacity
{
    private const int NearFullPercent = 90;

    internal sealed record Volume(string Root, long? TotalBytes, long? FreeBytes)
    {
        internal double? UsedPercent => TotalBytes is > 0 and var total && FreeBytes is >= 0 and var free && free <= total
            ? Math.Round(100d * (total - free) / total, 1) : null;
    }

    internal static bool Matches(string question) => Question().IsMatch(question);

    internal static IReadOnlyList<Volume> Read(CancellationToken token)
    {
        var volumes = new List<Volume>();
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return volumes;
        }

        foreach (var drive in drives)
        {
            token.ThrowIfCancellationRequested();
            if (drive.DriveType != DriveType.Fixed) continue;
            try
            {
                volumes.Add(drive.IsReady
                    ? new(drive.Name, drive.TotalSize, drive.TotalFreeSpace)
                    : new(drive.Name, null, null));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                volumes.Add(new(drive.Name, null, null));
            }
        }
        return volumes;
    }

    internal static string? Format(IReadOnlyList<Volume> volumes, DateTimeOffset observedAt)
    {
        if (volumes.Count == 0) return null;
        var ordered = volumes.OrderByDescending(volume => volume.UsedPercent)
            .ThenBy(volume => volume.Root, StringComparer.OrdinalIgnoreCase).ToArray();
        var lines = new List<string>
        {
            Strings.DetailFreeSpace,
            Strings.Format(Strings.AiReadingsAt, AiSkillData.Timestamp(observedAt))
        };
        var threshold = Strings.Format(Strings.PercentInteger, NearFullPercent);
        if (ordered.Any(volume => volume.UsedPercent is not null) &&
            ordered.All(volume => volume.UsedPercent is null or < NearFullPercent))
            lines.Add(Strings.Format(Strings.AiDiskCapacityBelowThreshold, threshold));

        foreach (var volume in ordered)
        {
            if (volume.UsedPercent is not { } used)
            {
                lines.Add($"{volume.Root} · {Strings.Unavailable}");
                continue;
            }
            var row = Strings.Format(Strings.AiDiskCapacityRow, volume.Root,
                UsageText.Bytes(volume.FreeBytes!.Value), UsageText.Bytes(volume.TotalBytes!.Value),
                Strings.Format(Strings.PercentOneDecimal, used));
            if (used >= NearFullPercent)
                row += $" · {Strings.Format(Strings.AiDiskCapacityNearFull, threshold)}";
            lines.Add(row);
        }
        return string.Join("\n", lines);
    }

    [GeneratedRegex(@"^\s*(?:please\s+)?(?:do\s+I\s+need\s+more\s+disk\s+space|" +
        @"(?:are|is)\s+(?:any\s+of\s+)?(?:my|the)\s+(?:local\s+)?(?:disks?|drives?|volumes?)\s+(?:(?:getting|nearly|almost)\s+full|full|(?:running\s+)?low\s+on\s+(?:disk\s+)?space|running\s+out\s+of\s+(?:disk\s+)?space)|" +
        @"how\s+much\s+(?:free\s+(?:disk\s+)?space|disk\s+space)\s+(?:do\s+I\s+have|is\s+left)|" +
        @"how\s+much\s+(?:(?:free|disk)\s+)?space\s+is\s+left\s+on\s+my\s+(?:disks?|drives?|volumes?|ssd)|" +
        @"(?:show(?:\s+me)?|check|list)\s+(?:my\s+)?(?:free\s+(?:disk\s+)?space|disk\s+(?:space|capacity))(?:\s+on\s+my\s+(?:disks?|drives?|volumes?))?)(?:\s+right\s+now)?\s*[?.!]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Question();
}
