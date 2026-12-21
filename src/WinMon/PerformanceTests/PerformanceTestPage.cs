using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinMon.Controls;

namespace WinMon.PerformanceTests;

internal abstract class PerformanceTestPage : UserControl
{
    internal PerformanceTestFooter Footer { get; } = new();
    protected Button RunButton => Footer.RunButton;
    protected Button CopyButton => Footer.CopyButton;
    protected TextBlock RunLabel => Footer.RunLabel;
    protected TextBlock Status => Footer.Status;

    internal abstract Task RunOrStopAsync();
    internal abstract void ClosePage();
    internal abstract void RefreshChart();

    /// <summary>Copies the page's result, if any; <paramref name="reported"/> replaces the busy-clipboard notice.</summary>
    protected void EnableCopy(Func<string?> result, Action<bool>? reported = null)
    {
        CopyButton.Click += (_, _) =>
        {
            if (result() is not { } text) return;
            var copied = true;
            try
            {
                Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true);
            }
            catch (ExternalException ex)
            {
                Trace.TraceWarning("PerformanceTest.ClipboardFailed: {0}", ex.ErrorCode);
                copied = false;
            }

            if (reported is not null) reported(copied);
            else if (!copied)
                MessageDialog.ShowNotice(Window.GetWindow(this), Strings.TheClipboardIsUnavailableTryCopyAgain,
                    Strings.CopyResult);
        };
    }
}

internal static class PerformanceChartText
{
    /// <summary>Muted 11 px axis or legend text for a benchmark chart.</summary>
    internal static FormattedText MutedText(this FrameworkElement chart, string text)
    {
        return new FormattedText(text, CultureInfo.CurrentUICulture, chart.FlowDirection, new Typeface("Segoe UI"),
            11, (Brush)chart.FindResource("Muted"), VisualTreeHelper.GetDpi(chart).PixelsPerDip);
    }
}