using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinMon.NetworkSetup;

internal sealed partial class ProcessWaitPrivilege(SafeAccessTokenHandle token, ProcessWaitPrivilege.State previous)
    : IDisposable
{
    internal static IDisposable Enable()
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x28, out var token))
        {
            var error = Marshal.GetLastPInvokeError();
            token.Dispose();
            throw new Win32Exception(error);
        }
        try
        {
            if (!LookupPrivilegeValue(null, "SeDebugPrivilege", out var id))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            var requested = new State { Count = 1, Id = id, Attributes = 2 };
            var adjusted = AdjustTokenPrivileges(token, 0, in requested, (uint)Marshal.SizeOf<State>(),
                out var previous, out _);
            var error = Marshal.GetLastPInvokeError();
            // TRUE with ERROR_NOT_ALL_ASSIGNED still means the privilege is unavailable.
            if (!adjusted || error != 0) throw new Win32Exception(error);
            return new ProcessWaitPrivilege(token, previous);
        }
        catch
        {
            token.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (token.IsClosed) return;
        try
        {
            if (previous.Count == 0) return;
            var restored = AdjustTokenPrivileges(token, 0, in previous, (uint)Marshal.SizeOf<State>(), out _, out _);
            var error = Marshal.GetLastPInvokeError();
            if (!restored || error != 0) throw new Win32Exception(error);
        }
        finally { token.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid
    {
        internal uint Low;
        internal int High;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct State
    {
        internal uint Count;
        internal Luid Id;
        internal uint Attributes;
    }

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);

    [LibraryImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LookupPrivilegeValue(string? system, string name, out Luid id);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AdjustTokenPrivileges(SafeAccessTokenHandle token, int disableAll, in State requested,
        uint length, out State previous, out uint needed);
}
