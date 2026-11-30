using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using WinMon.Controls;
using WinMon.Stress;

namespace WinMon;

public partial class MainWindow
{
    private async void OnOpenIncident(object sender, RoutedEventArgs e)
    {
        if (IsClosing) return;
        OpenFlightRecorder();
        if (_flightRecorder is { } recorder) await recorder.ChooseRecordingAsync();
    }

    private void OnExitWinMon(object sender, RoutedEventArgs e) => Close();

    private void OnFullView(object sender, RoutedEventArgs e)
    {
        ((MenuItem)sender).IsChecked = true;
        SetCompactView(false);
    }

    private void OnAboutWinMon(object sender, RoutedEventArgs e) => ShowHardwareInfo(true);

    private void OnStressTest(object sender, RoutedEventArgs e)
    {
        if (IsClosing) return;
        try
        {
            using var process = Process.Start(StressWorker.LaunchInfo("--stress-test"));
        }
        catch (Win32Exception ex)
        {
            Trace.TraceWarning("Could not launch WinMon Stress Test: {0}", ex.Message);
            MessageDialog.ShowNotice(this, Strings.StressFailed, Strings.StressTitle);
        }
    }
}
