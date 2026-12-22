using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MonCore.Windows.Monitoring;

/// <summary>The SCM handle, status record and imports shared by the service readers, control and identity checks.</summary>
internal static class ServiceControlNative
{
    internal sealed class Handle : SafeHandleZeroOrMinusOneIsInvalid, WindowsServices.IServiceHandle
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

    [StructLayout(LayoutKind.Sequential)]
    internal struct Status
    {
        public uint Type, State, Controls, ExitCode, ServiceExitCode, Checkpoint, WaitHint, ProcessId, Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct QueryServiceConfigData
    {
        public uint ServiceType, StartType, ErrorControl;
        public IntPtr BinaryPathName, LoadOrderGroup;
        public uint TagId;
        public IntPtr Dependencies, ServiceStartName, DisplayName;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryServiceConfig(Handle service, IntPtr memory, uint size, out uint needed);

    internal static bool QueryStatus(Handle service, out Status status)
    {
        return QueryServiceStatusEx(service, 0, out status, Marshal.SizeOf<Status>(), out _);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern Handle OpenSCManagerW(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern Handle OpenServiceW(Handle manager, string name, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool StartServiceW(Handle service, int count, nint arguments);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(Handle service, int level, out Status status, int size,
        out int needed);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(nint handle);
}
