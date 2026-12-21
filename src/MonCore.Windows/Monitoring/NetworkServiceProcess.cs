using System.Runtime.InteropServices;
using static MonCore.Windows.Monitoring.ServiceControlNative;

namespace MonCore.Windows.Monitoring;

/// <summary>Reads the installed network service PID without treating an unreadable service as stopped.</summary>
public static class NetworkServiceProcess
{
    public static NetworkServiceProcessStatus Read()
    {
        return Read(OpenManager, OpenService, QueryProcess);
    }

    internal static NetworkServiceProcessStatus Read(Func<Handle> openManager,
        Func<Handle, (Handle Service, int Error)> openService,
        Func<Handle, (bool Succeeded, uint State, uint ProcessId)> queryStatus)
    {
        using var manager = openManager();
        if (manager.IsInvalid) return new(null, true);
        var opened = openService(manager);
        using var service = opened.Service;
        if (service.IsInvalid) return new(null, opened.Error != 1060);
        var status = queryStatus(service);
        return status.Succeeded
            ? new(status.State != 1 && status.ProcessId != 0 ? checked((int)status.ProcessId) : null, false)
            : new(null, true);
    }

    private static Handle OpenManager()
    {
        return OpenSCManagerW(null, null, 1);
    }

    private static (Handle Service, int Error) OpenService(Handle manager)
    {
        var service = OpenServiceW(manager, NetworkServiceProtocol.ServiceName, 4);
        return (service, Marshal.GetLastWin32Error());
    }

    private static (bool Succeeded, uint State, uint ProcessId) QueryProcess(Handle service)
    {
        var succeeded = QueryStatus(service, out var status);
        return (succeeded, status.State, status.ProcessId);
    }
}

/// <param name="ProcessId">The running own-process service PID; null if stopped or unavailable.</param>
/// <param name="Unreadable">True when access or an SCM error prevented a reliable answer.</param>
public readonly record struct NetworkServiceProcessStatus(int? ProcessId, bool Unreadable);