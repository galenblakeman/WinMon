using System.ComponentModel;
using System.ServiceProcess;
using Microsoft.Win32;
using MonCore.Windows.Monitoring;

namespace WinMon.Monitoring;

internal static class ProtectedServiceEndpointsPresence
{
    // Include incomplete installations, so uninstall reports an orphan instead of silently skipping it.
    internal static bool IsPresent(ProtectedServiceEndpoint endpoint)
    {
        if (Directory.Exists(endpoint.InstallDirectory)) return true;
        using (var registration = Registry.LocalMachine.OpenSubKey(
                   @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + endpoint.ServiceName))
            if (registration is not null) return true;
        using var service = new ServiceController(endpoint.ServiceName);
        try { _ = service.Status; return true; }
        catch (InvalidOperationException error) when (error.InnerException is Win32Exception { NativeErrorCode: 1060 })
        {
            return false;
        }
    }
}
