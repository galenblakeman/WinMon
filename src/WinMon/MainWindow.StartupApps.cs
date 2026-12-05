using System;
using System.ComponentModel;
using System.IO;
using System.Security;
using System.Threading.Tasks;
using System.Xml;
using MonCore.Windows.Monitoring;
using MonCore.Monitoring;
using WinMon.Monitoring;

namespace WinMon;

public partial class MainWindow
{
    private bool _startupAppsLoading;
    private StartupLoadCapture? _startupCapture;

    private void InitializeStartupLoad()
    {
        if (_diagnosticMode) return;
        _startupCapture = new StartupLoadCapture(() => Session.Usage.Apps);
        Session.LiveSampleRecorded += CaptureStartupLoad;
    }

    private void CaptureStartupLoad(MonitorSample sample)
    {
        if (_diagnosticMode || IsClosing || _startupCapture?.Observe(Session.Usage.Since, sample.Timestamp) is not
                { } load) return;
        StartupAppsView.UpdateLoad(load);
    }

    private async void RefreshStartupApps()
    {
        if (_startupAppsLoading || IsClosing || _diagnosticMode) return;
        _startupAppsLoading = true;
        try
        {
            var result = await Task.Run(() =>
            {
                var inventory = StartupInventory.Read();
                (DateTimeOffset Timestamp, TimeSpan Duration)? boot;
                try { boot = new WindowsHistoryEventReader().ReadLatestBoot(Lifetime.Token); }
                catch (Exception ex) when (ex is Win32Exception or InvalidDataException or UnauthorizedAccessException or SecurityException or XmlException)
                { boot = null; }
                return (inventory, boot);
            }, Lifetime.Token);
            if (!IsClosing) StartupAppsView.Update(result.inventory.Entries, result.inventory.Complete, result.boot);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or SecurityException)
        {
            if (!IsClosing) StartupAppsView.Update([], false, null);
        }
        finally
        {
            _startupAppsLoading = false;
        }
    }
}
