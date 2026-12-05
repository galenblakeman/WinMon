using System.Globalization;
using Spectre.Console.Rendering;

namespace MonCore.Terminal;

public static class TerminalText
{
    public static string Fit(string value, int width)
    {
        if (width <= 0) return "";
        var clean = SafeText(value.Replace("\t", "  ", StringComparison.Ordinal));
        var segment = new Segment(clean);
        var clipped = Segment.Truncate(segment, width)?.Text ?? "";
        return clipped == clean ? clean : (Segment.Truncate(segment, width - 1)?.Text ?? "") + "…";
    }

    /// <summary>Remove terminal controls and Unicode formatting characters from untrusted text.</summary>
    public static string SafeText(string value) => string.Concat(value.Where(c => !char.IsControl(c) &&
        CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format));
}
