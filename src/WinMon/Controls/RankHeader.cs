using System.Windows;
using System.Windows.Controls;

namespace WinMon.Controls;

/// <summary>Column headings that also choose the ranking.</summary>
internal static class RankHeader
{
    internal static void UnderlineOnHover(TextBlock header)
    {
        header.MouseEnter += (_, _) => header.TextDecorations = TextDecorations.Underline;
        header.MouseLeave += (_, _) => header.TextDecorations = null;
    }

    internal static void Mark(TextBlock header, string label, bool active)
    {
        header.Text = active ? label + " ▾" : label;
        header.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        // Each new resource reference is resolved again, so set one only when the heading changes state.
        if (header.Tag is bool shown && shown == active) return;
        header.Tag = active;
        header.SetResourceReference(TextBlock.ForegroundProperty, active ? "Text" : "Muted");
    }
}
