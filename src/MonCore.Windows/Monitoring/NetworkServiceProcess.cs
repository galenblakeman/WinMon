using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MonCore.Windows.Monitoring;

/// <summary>Reads the installed network service PID without treating an unreadable service as stopped.</summary>
public static class NetworkServiceProcess
{
    public static NetworkServiceProcessStatus Read()
    {
        return Read(OpenManager, OpenService, QueryStatus);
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

    private static (bool Succeeded, uint State, uint ProcessId) QueryStatus(Handle service)
    {
        var succeeded = QueryServiceStatusEx(service, 0, out var status, Marshal.SizeOf<Status>(), out _);
        return (succeeded, status.State, status.ProcessId);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Type, State, Controls, ExitCode, ServiceExitCode, Checkpoint, WaitHint, ProcessId, Flags;
    }

    internal sealed class Handle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Handle() : base(true)
        {
        }

        internal Handle(IntPtr value) : base(false)
        {
            SetHandle(value);
        }

        protected override bool ReleaseHandle()
        {
            return CloseServiceHandle(handle);
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Handle OpenSCManagerW(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Handle OpenServiceW(Handle manager, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(Handle service, int level, out Status status, int size,
        out int needed);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr service);
}

/// <param name="ProcessId">The running own-process service PID; null if stopped or unavailable.</param>
/// <param name="Unreadable">True when access or an SCM error prevented a reliable answer.</param>
public readonly record struct NetworkServiceProcessStatus(int? ProcessId, bool Unreadable);