namespace WinMon.Preferences;

/// <summary>How each resource readout draws its live level and recent peak, in Settings order.</summary>
/// <remarks>Saved by name, so the order can change; the first value is the default.</remarks>
public enum GaugeStyle
{
    Bowl,
    Needle,
    SegmentedArc,
    LeftBar,
    BottomBar,
    SegmentedBar,
    HistoryLine,
    HistoryBars,
    HistoryBackdrop,
    None
}

internal static class GaugeStyleTraits
{
    internal static bool IsArc(this GaugeStyle style)
    {
        return style is GaugeStyle.Needle or GaugeStyle.Bowl or GaugeStyle.SegmentedArc;
    }

    /// <summary>Whether the style charts the peak window rather than only its latest reading.</summary>
    internal static bool IsHistory(this GaugeStyle style)
    {
        return style is GaugeStyle.HistoryLine or GaugeStyle.HistoryBars or GaugeStyle.HistoryBackdrop;
    }

    /// <summary>Whether the recent peak is printed beside the resource name.</summary>
    internal static bool HasPeakLabel(this GaugeStyle style)
    {
        return style.IsArc() || style.IsHistory();
    }
}