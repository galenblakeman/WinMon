using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;

namespace WinMon.Controls;

internal sealed partial class ThirdPartyLicensesWindow : Window
{
    internal ThirdPartyLicensesWindow()
    {
        InitializeComponent();
        WindowTheme.Attach(this);
        DesktopItems.ItemsSource = ThirdPartyLicenses.Desktop;
#if WINMON_STORE
        SensorSection.Visibility = Visibility.Collapsed;
#else
        SensorItems.ItemsSource = ThirdPartyLicenses.SensorService;
#endif
    }

    private void OnLicenseNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Trace.TraceWarning("Could not open license {0}: {1}", e.Uri, ex.Message);
        }

        e.Handled = true;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
