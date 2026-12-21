using System.Globalization;
using Spectre.Console.Rendering;

namespace MonCore.Terminal;

public static class TerminalText
{
    public static string Fit(string value, int width) => Fit(value, width, '…');

    internal static string Fit(string value, int width, char truncationMarker)
    {
        if (width <= 0) return "";
        var clean = SafeText(value.Replace("\t", "  ", StringComparison.Ordinal));
        var segment = new Segment(clean);
        var clipped = Segment.Truncate(segment, width)?.Text ?? "";
        return clipped == clean ? clean : (Segment.Truncate(segment, width - 1)?.Text ?? "") + truncationMarker;
    }

    /// <summary>Fit <paramref name="value"/> to <paramref name="width"/> terminal cells and pad it to fill them.</summary>
    public static string Pad(string value, int width, bool alignRight = false, char padding = ' ')
    {
        var fitted = Fit(value, width);
        var fill = new string(padding, Math.Max(0, width - new Segment(fitted).CellCount()));
        return alignRight ? fill + fitted : fitted + fill;
    }

    /// <summary>Remove terminal controls and Unicode formatting characters from untrusted text.</summary>
    public static string SafeText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        for (var index = 0; index < value.Length;)
        {
            if (IsControlOrFormat(value, index)) return RemoveControls(value, index);
            index += char.IsSurrogatePair(value, index) ? 2 : 1;
        }

        return value;
    }

    private static string RemoveControls(string value, int firstControl)
    {
        Span<char> clean = value.Length <= 256 ? stackalloc char[value.Length] : new char[value.Length];
        value.AsSpan(0, firstControl).CopyTo(clean);
        var written = firstControl;
        var start = firstControl;
        for (var index = firstControl; index < value.Length;)
        {
            var length = char.IsSurrogatePair(value, index) ? 2 : 1;
            if (IsControlOrFormat(value, index))
            {
                var run = value.AsSpan(start, index - start);
                run.CopyTo(clean[written..]);
                written += run.Length;
                start = index + length;
            }

            index += length;
        }

        var tail = value.AsSpan(start);
        tail.CopyTo(clean[written..]);
        return new string(clean[..(written + tail.Length)]);
    }

    private static bool IsControlOrFormat(string value, int index) =>
        CharUnicodeInfo.GetUnicodeCategory(value, index) is UnicodeCategory.Control or UnicodeCategory.Format;
}
