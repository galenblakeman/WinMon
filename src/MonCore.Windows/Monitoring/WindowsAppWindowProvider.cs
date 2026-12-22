using System.Runtime.InteropServices;

namespace MonCore.Windows.Monitoring;

/// <summary>Observes window ownership and frozen windows once per sample, without opening each process.</summary>
internal sealed class WindowsAppWindowProvider
{
    private const int DwmwaCloaked = 14;
    private readonly HashSet<int> _processIds = [];
    private readonly HashSet<int> _notResponding = [];
    private readonly EnumWindowsCallback _callback;

    public WindowsAppWindowProvider()
    {
        _callback = Observe;
    }

    /// <summary>Owners of a window that has handled no input for about five seconds; reused on the next capture.</summary>
    public IReadOnlySet<int> NotResponding => _notResponding;

    // The returned set is reused on the next capture. A failed enumeration is unavailable, not background.
    public IReadOnlySet<int>? Capture()
    {
        _processIds.Clear();
        _notResponding.Clear();
        return EnumWindows(_callback, 0) ? _processIds : null;
    }

    private bool Observe(nint window, nint parameter)
    {
        // Minimized windows retain WS_VISIBLE and remain apps. Hidden tray-only windows do not.
        if (IsWindowVisible(window) && GetWindow(window, 4 /* GW_OWNER */) == 0 &&
            GetWindowThreadProcessId(window, out var processId) != 0)
        {
            _processIds.Add((int)processId);
            // Windows cloaks the windows of Store apps it suspends. Those are paused, not frozen.
            if (IsHungAppWindow(window) && !IsCloaked(window)) _notResponding.Add((int)processId);
        }

        return true;
    }

    private static bool IsCloaked(nint window)
    {
        return DwmGetWindowAttribute(window, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0;
    }

    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    // Reads state the window manager already keeps. It sends the window no message, so a frozen app cannot block it.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsHungAppWindow(nint window);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}