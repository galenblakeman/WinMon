using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Threading.Tasks;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;

namespace WinMon;

public partial class MainWindow
{
    private bool _startupAppsLoading;
    private bool _startupRefreshPending;
    private bool _startupSettingsOpened;
    internal StartupLoadCapture? _startupCapture;

    private void InitializeStartupLoad()
    {
        Activated += (_, _) => OnStartupSettingsReturned();
        if (_diagnosticMode) return;
        _startupCapture = new StartupLoadCapture(() => Session.Usage.Apps);
        Session.LiveSampleRecorded += CaptureStartupLoad;
    }

    private void OpenStartupSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true })?.Dispose();
            _startupSettingsOpened = true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            MessageDialog.ShowNotice(this, ex.Message, Strings.StartupManageInWindows);
        }
    }

    private void OnStartupSettingsReturned()
    {
        if (!_startupSettingsOpened) return;
        _startupSettingsOpened = false;
        RefreshStartupApps();
    }

    private void CaptureStartupLoad(MonitorSample sample)
    {
        if (_diagnosticMode || IsClosing || _startupCapture?.Observe(Session.Usage.Since, sample.Timestamp) is not
                { } load) return;
        StartupAppsView.UpdateLoad(load);
    }

    private async void RefreshStartupApps() => await RefreshStartupAppsAsync();

    private async Task RefreshStartupAppsAsync()
    {
        if (IsClosing || (_diagnosticMode && StartupInventoryReaderForFixture is null)) return;
        if (_startupAppsLoading)
        {
            _startupRefreshPending = true;
            return;
        }
        _startupAppsLoading = true;
        try
        {
            do
            {
                _startupRefreshPending = false;
                await ReadStartupAppsAsync();
            } while (_startupRefreshPending && !IsClosing && !Lifetime.IsCancellationRequested);
        }
        finally
        {
            _startupAppsLoading = false;
        }
    }

    private async Task ReadStartupAppsAsync()
    {
        try
        {
            var inventory = await Task.Run(StartupInventoryReaderForFixture ?? StartupInventory.Read,
                Lifetime.Token);
            if (!IsClosing) StartupAppsView.Update(inventory.Entries, inventory.Complete, inventory.Unreadable);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or SecurityException)
        {
            if (!IsClosing) StartupAppsView.Update([], false);
        }
    }
}
