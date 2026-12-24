using System.ComponentModel;
using System.Diagnostics;
using System.Windows;

namespace WinMon.Controls;

/// <summary>Opens the capture report folder in File Explorer, creating it first.</summary>
internal static class ExplorerFolder
{
    internal static void OpenCaptures(Window? owner, string folder, Action<ProcessStartInfo>? start = null)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var explorer = new ProcessStartInfo(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                { UseShellExecute = false, Arguments = $"\"{folder}\"" };
            if (start is null) Process.Start(explorer)?.Dispose();
            else start(explorer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       Win32Exception or InvalidOperationException)
        {
            MessageDialog.ShowNotice(owner, ex.Message, Strings.AutoCaptureFolder);
        }
    }
}
