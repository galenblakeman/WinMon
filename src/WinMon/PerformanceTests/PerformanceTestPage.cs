using System.Windows;
using System.Windows.Controls;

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

    protected void EnableCopy(RoutedEventHandler onCopy)
    {
        CopyButton.Click += onCopy;
    }
}