using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WinMon.Controls;
using WinMon.Stress;

namespace WinMon;

public partial class MainWindow
{
    private void CanOpenIncident(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = !IsClosing;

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
