using System.Globalization;
using System.Runtime.InteropServices;
using WinMon.Resources;

namespace WinMon.Mcp;

/// <summary>Independent, per-call approval on the user's interactive desktop.</summary>
internal static class LocalMcpApproval
{
    private const uint YesNo = 0x00000004;
    private const uint Warning = 0x00000030;
    private const uint DefaultNo = 0x00000100;
    private const uint SetForeground = 0x00010000;
    private const uint Topmost = 0x00040000;
    private const int Yes = 6;

    internal static bool Prompt(string operation)
    {
        if (Environment.GetEnvironmentVariable("WINMON_MCP_DISABLE_LOCAL_APPROVAL") == "1" ||
            !Environment.UserInteractive || !OperatingSystem.IsWindows()) return false;
        try
        {
            var message = string.Format(CultureInfo.CurrentCulture, Strings.McpSensitiveApprovalPrompt, operation);
            return MessageBoxW(0, message, Strings.McpSensitiveApprovalTitle,
                YesNo | Warning | DefaultNo | SetForeground | Topmost) == Yes;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or
                                       TypeInitializationException)
        {
            return false;
        }
    }

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
}
