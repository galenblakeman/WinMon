using System.Windows;
using System.Windows.Controls;

namespace WinMon.Controls;

internal sealed partial class TourCallout : UserControl
{
    internal TourCallout() => InitializeComponent();

    internal void SetNotice(string text)
    {
        Notice.Text = text;
        Notice.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
