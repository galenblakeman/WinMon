using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Windows;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Preferences;
using System;
using System.IO;
using System.Linq;

namespace WinMon;

public partial class MainWindow
{
    private readonly PerformanceRecorder _performanceRecorder;
    internal Action<ProcessStartInfo>? ShowPerformanceFolder { get; set; }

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
            _performanceRecorder.Record(new DashboardPerformanceObservation(generation, completed, drainId, started,
                completed, visible, chart, tab));
        }
    }

    private async void OpenPerformanceLogsFolder()
    {
        try
        {
            var folder = await _performanceRecorder.ResolveFolderAsync();
            if (IsClosing) return;
            var request = new ProcessStartInfo(folder) { UseShellExecute = true };
            if (ShowPerformanceFolder is { } show) show(request);
            else Process.Start(request);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException
                                       or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning("PerformanceRecording.OpenFolderFailed: {0}", ex);
            ShowPerformanceFolderFailure();
        }
    }

    private void ShowPerformanceFolderFailure()
    {
        if (IsClosing) return;
        var owner = OwnedWindows.OfType<SettingsWindow>().FirstOrDefault(window => window.IsActive)
                    ?? (Window)this;
        MessageDialog.ShowNotice(owner, Strings.OpenPerformanceLogsFolderFailed, Strings.OpenPerformanceLogsFolder);
    }
}