using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Windows;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Diagnostics;

namespace WinMon;

public partial class MainWindow
{
    private readonly PerformanceRecorder _performanceRecorder;

    internal void RefreshSamplePresentation(long generation, long drainId)
    {
        if (generation == 0)
        {
            RefreshPresentation();
            return;
        }

        var started = Stopwatch.GetTimestamp();
        var visible = IsVisible && WindowState != WindowState.Minimized;
        var chart = (int)_preferences.ResourceChartType;
        var tab = _preferences.SelectedActivityTab;
        try
        {
            RefreshPresentation();
        }
        finally
        {
            var completed = Stopwatch.GetTimestamp();
            _performanceRecorder.Record(new DashboardPerformanceObservation(generation, completed, drainId, started, completed, visible, chart, tab));
        }
    }

    private async void OpenPerformanceLogsFolder()
    {
        try
        {
            var folder = await _performanceRecorder.ResolveFolderAsync();
            if (IsClosing) return;
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException
                                       or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning("PerformanceRecording.OpenFolderFailed: {0}", ex);
            if (IsClosing) return;
            var owner = OwnedWindows.OfType<Preferences.SettingsWindow>().FirstOrDefault(window => window.IsActive)
                ?? (Window)this;
            MessageDialog.ShowNotice(owner, Strings.OpenPerformanceLogsFolderFailed, Strings.OpenPerformanceLogsFolder);
        }
    }
}
