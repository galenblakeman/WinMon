using System.Text;
using MonCore.Monitoring;

namespace WinMon.Controls;

internal static class MemoryGrowthText
{
    internal static string Report(IReadOnlyList<MemoryGrower> growers, bool saved)
    {
        var text = new StringBuilder();
        if (growers.Count == 0)
        {
            text.Append(Strings.Format(Strings.MemoryGrowthNone, MemoryGrowth.MinimumHours + 2,
                TableMetricText.Memory((ulong)MemoryGrowth.MinimumGrowthBytes)));
        }
        else
        {
            text.Append(Strings.MemoryGrowthHelp);
            foreach (var grower in growers)
                text.AppendLine().AppendLine().Append(Strings.Format(Strings.MemoryGrowthRow,
                    grower.AppName.Length > 0 ? grower.AppName : grower.Name, grower.ProcessId,
                    TableMetricText.Memory((ulong)grower.FromBytes), TableMetricText.Memory((ulong)grower.ToBytes),
                    TableMetricText.Memory((ulong)grower.GrowthBytes), grower.Hours));
        }

        if (!saved) text.AppendLine().AppendLine().Append(Strings.MemoryGrowthNotSaved);
        return text.ToString();
    }
}
