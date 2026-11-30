using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WinMon.Controls;
using WinMon.Shortcuts;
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
            MessageDialog.ShowNotice(this, Strings.StressLaunchFailed, Strings.StressTitle);
        }
    }
}
