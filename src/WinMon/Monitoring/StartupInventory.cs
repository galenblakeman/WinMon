using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using MonCore.Windows.Monitoring;
using WinMon.Shortcuts;

namespace WinMon.Monitoring;

internal enum StartupSource { UserRun, MachineRun, UserFolder, MachineFolder }
internal enum StartupState { Enabled, Disabled, Unknown }

internal sealed record StartupEntry(string Name, StartupSource Source, string Command, string Location,
    string DisplayName = "", string Publisher = "", StartupState State = StartupState.Unknown);
internal sealed record StartupInventoryResult(IReadOnlyList<StartupEntry> Entries, bool Complete);

internal static class StartupInventory
{
    internal static StartupInventoryResult Read()
    {
        var inventory = WindowsStartupInventory.Read();
        return new StartupInventoryResult(
            inventory.Entries.Select(Convert).Select(WithMetadata).OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            inventory.Complete);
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

    private static string? ResolveExecutableCandidate(string value)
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

    internal static bool ReadRun(RegistryKey hive, StartupSource source, List<StartupEntry> entries,
        string path = WindowsStartupInventory.RunPath)
    {
        var registrations = new List<WindowsStartupRegistration>();
        var complete = WindowsStartupInventory.ReadRun(hive, (WindowsStartupSource)source, registrations, path);
        entries.AddRange(registrations.Select(Convert));
        return complete;
    }

    internal static bool ReadFolder(string path, RegistryKey hive, StartupSource source, List<StartupEntry> entries)
    {
        var registrations = new List<WindowsStartupRegistration>();
        var complete = WindowsStartupInventory.ReadFolder(path, hive, (WindowsStartupSource)source, registrations);
        entries.AddRange(registrations.Select(Convert));
        return complete;
    }

    internal static StartupState DecodeApprovalState(byte[]? data) => (StartupState)WindowsStartupInventory.DecodeApprovalState(data);

    private static StartupEntry Convert(WindowsStartupRegistration entry) =>
        new(entry.Name, (StartupSource)entry.Source, entry.Command, entry.Location, State: (StartupState)entry.State);
}
