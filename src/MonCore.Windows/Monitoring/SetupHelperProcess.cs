using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MonCore.Windows.Monitoring;

// A child started by the elevated coordinator must be inspected with query rights,
// rather than Process.Handle/WaitForExitAsync reopening it with all-access rights.
public sealed class SetupHelperProcess : IDisposable
{
    private readonly SafeProcessHandle _handle;
    public int Id { get; }

    public SetupHelperProcess(int id, long? expectedCreationTime = null)
    {
        Id = id;
        _handle = OpenProcess(0x1000, false, id);
        try
        {
            if (_handle.IsInvalid || !GetProcessTimes(_handle, out var creation, out var exit, out _, out _) || exit != 0)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot inspect service setup process.");
            if (expectedCreationTime is { } expected && expected != creation)
                throw new UnauthorizedAccessException("Service setup process changed.");
        }
        catch { _handle.Dispose(); throw; }
    }

    public static SetupHelperProcess Take(Process process)
    {
        using (process) return new SetupHelperProcess(process.Id);
    }

    public int ExitCode
    {
        get
        {
            if (!GetExitCodeProcess(_handle, out var code)) throw new Win32Exception();
            return code;
        }
    }

    public bool HasExited => ExitCode != 259;

    public async Task WaitForExitAsync(CancellationToken token = default)
    {
        while (!HasExited) await Task.Delay(50, token).ConfigureAwait(false);
    }

    public void Dispose() => _handle.Dispose();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit,
        out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int exitCode);
}
