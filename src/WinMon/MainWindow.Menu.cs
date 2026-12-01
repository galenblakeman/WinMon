using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WinMon.Controls;
using WinMon.DiskSpeed;
using WinMon.MemorySpeedTest;
using WinMon.Shortcuts;
using WinMon.SpeedTest;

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

    private bool TryHandleDesktopMenuShortcut(KeyEventArgs e, ModifierKeys modifiers)
    {
        var item = (e.Key, modifiers) switch
        {
            (Key.E, ModifierKeys.Control) => ExportMenuItem,
            (Key.P, ModifierKeys.Control) => SettingsMenuItem,
            (Key.I, ModifierKeys.Control | ModifierKeys.Shift) => HardwareInfoMenuItem,
            _ => null
        };
        if (item is null) return false;

        e.Handled = true;
        if (!IsClosing && !e.IsRepeat && item.IsEnabled)
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return true;
    }

    private void OnKeyboardShortcuts(object sender, RoutedEventArgs e)
    {
        if (IsClosing) return;

        var dialog = new KeyboardShortcutsWindow(_preferences.ShowGesture,
            _hotkeyStatus is HotkeyStatus.InUse or HotkeyStatus.Failed) { Owner = this };
        dialog.ShowDialog();
        if (!IsClosing) Keyboard.Focus(HelpMenu);
    }

    private void OnFullView(object sender, RoutedEventArgs e)
    {
        ((MenuItem)sender).IsChecked = true;
        SetCompactView(false);
    }

    private void OnStressTest(object sender, RoutedEventArgs e) =>
        LaunchTool("--stress-test", Strings.StressLaunchFailed, Strings.StressTitle);

    private void OnNetworkSpeedTest(object sender, RoutedEventArgs e) =>
        LaunchTool(SpeedTestWindow.Argument, Strings.SpeedTestLaunchFailed, Strings.SpeedTestTitle);

    private void OnMemorySpeedTest(object sender, RoutedEventArgs e) =>
        LaunchTool(MemorySpeedTestWindow.Argument, Strings.MemoryTestLaunchFailed, Strings.MemoryTestTitle);

    private void OnDiskSpeedTest(object sender, RoutedEventArgs e) =>
        LaunchTool(DiskSpeedTestWindow.Argument, Strings.DiskTestLaunchFailed, Strings.DiskTestTitle);

    private void LaunchTool(string argument, string failureMessage, string title)
    {
        if (IsClosing) return;
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
        }
        catch (Win32Exception ex)
        {
            Trace.TraceWarning("Could not launch WinMon tool {0}: {1}", argument, ex.NativeErrorCode);
            MessageDialog.ShowNotice(this, failureMessage, title);
        }
    }
}
