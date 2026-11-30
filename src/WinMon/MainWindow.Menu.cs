using System.Windows;
using System.Windows.Controls;
using WinMon.Controls;

namespace WinMon;

public partial class MainWindow
{
    private StressTestWindow? _stressTest;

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
        if (_stressTest is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        var window = new StressTestWindow { Owner = this };
        window.Closed += (_, _) => _stressTest = null;
        _stressTest = window;
        window.Show();
    }
}
