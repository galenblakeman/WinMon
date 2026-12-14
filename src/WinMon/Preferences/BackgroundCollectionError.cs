using System.ComponentModel;
using System.Runtime.InteropServices;
using WinMon.Monitoring;

namespace WinMon.Preferences;

internal static class BackgroundCollectionError
{
    internal static string Describe(Exception error)
    {
        var detail = error is NetworkSetupFailedException setup
            ? Strings.Format(Strings.BackgroundCollectionSetupError, setup.Phase,
                setup.Detail ?? SystemMessage(setup.ErrorCode), setup.ErrorCode)
            : error.Message;
        return Strings.Format(Strings.BackgroundCollectionOperationFailed, detail);
    }

    private static string SystemMessage(int code) => code < 0
        ? Marshal.GetExceptionForHR(code)?.Message ?? new Win32Exception(code).Message
        : new Win32Exception(code).Message;
}
