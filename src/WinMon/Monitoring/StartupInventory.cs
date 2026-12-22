using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using MonCore.Windows.Monitoring;
using WinMon.Shortcuts;

namespace WinMon.Monitoring;

internal sealed record StartupEntry(string Name, WindowsStartupSource Source, string Command, string Location,
    string DisplayName = "", string Publisher = "", WindowsStartupState State = WindowsStartupState.Unknown);
internal sealed record StartupInventoryResult(IReadOnlyList<StartupEntry> Entries, bool Complete)
{
    internal IReadOnlyList<WindowsStartupSource> Unreadable { get; init; } = [];
}

internal static class StartupInventory
{
    internal static StartupInventoryResult Read()
    {
        var inventory = WindowsStartupInventory.Read();
        return new StartupInventoryResult(
            inventory.Entries.Select(Convert).Select(WithMetadata).OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            inventory.Complete) { Unreadable = inventory.Unreadable };
    }

    internal static StartupEntry WithMetadata(StartupEntry entry)
    {
        try
        {
            var path = ResolveExecutableCandidate(entry.Command);
            if (path is null || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                return entry;
            var info = FileVersionInfo.GetVersionInfo(path);
            var name = info.FileDescription?.Trim();
            if (string.IsNullOrWhiteSpace(name)) name = info.ProductName?.Trim();
            return entry with { DisplayName = name ?? "", Publisher = info.CompanyName?.Trim() ?? "" };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   System.Security.SecurityException or Win32Exception or COMException)
        {
            return entry;
        }
    }

    internal static string? ResolveExecutableCandidate(string value)
    {
        var command = Environment.ExpandEnvironmentVariables(value).Trim();
        if (command.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            return StartMenuShortcut.ReadTarget(command);
        if (command.StartsWith('"'))
        {
            var closing = command.IndexOf('"', 1);
            return closing > 1 ? command[1..closing] : null;
        }

        var ending = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return ending >= 0 ? command[..(ending + 4)] : null;
    }

    private static StartupEntry Convert(WindowsStartupRegistration entry) =>
        new(entry.Name, entry.Source, entry.Command, entry.Location, State: entry.State);
}
