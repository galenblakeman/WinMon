using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinMon.Shortcuts;

namespace WinMon.Monitoring;

internal enum StartupSource { UserRun, MachineRun, UserFolder, MachineFolder }
internal enum StartupState { Enabled, Disabled, Unknown }

internal sealed record StartupEntry(string Name, StartupSource Source, string Command, string Location,
    string DisplayName = "", string Publisher = "", StartupState State = StartupState.Unknown);
internal sealed record StartupInventoryResult(IReadOnlyList<StartupEntry> Entries, bool Complete);

internal static class StartupInventory
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovalPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    internal static StartupInventoryResult Read()
    {
        var entries = new List<StartupEntry>();
        var complete = ReadRun(Registry.CurrentUser, StartupSource.UserRun, entries);
        complete &= ReadRun(Registry.LocalMachine, StartupSource.MachineRun, entries);
        complete &= ReadRun(Registry.LocalMachine, StartupSource.MachineRun, entries, Run32Path);
        complete &= ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Registry.CurrentUser, StartupSource.UserFolder, entries);
        complete &= ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Registry.LocalMachine, StartupSource.MachineFolder, entries);
        return new StartupInventoryResult(
            entries.Select(WithMetadata).OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), complete);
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
        string path = RunPath)
    {
        try
        {
            using var key = hive.OpenSubKey(path, false);
            if (key is null) return true;
            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is not string command || string.IsNullOrWhiteSpace(command)) continue;
                entries.Add(new StartupEntry(name, source, command, $"{hive.Name}\\{path}",
                    State: ReadApprovalState(hive, path == Run32Path ? "Run32" : "Run", name)));
            }
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    internal static bool ReadFolder(string path, RegistryKey hive, StartupSource source, List<StartupEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path))
            {
                if (Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                entries.Add(new StartupEntry(Path.GetFileNameWithoutExtension(file), source, file, path,
                    State: ReadApprovalState(hive, "StartupFolder", Path.GetFileName(file))));
            }
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private static StartupState ReadApprovalState(RegistryKey hive, string category, string name)
    {
        try
        {
            using var approval = hive.OpenSubKey(ApprovalPath + category, false);
            if (approval is null || !approval.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
                return StartupState.Enabled;
            return DecodeApprovalState(approval.GetValue(name) as byte[]);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return StartupState.Unknown;
        }
    }

    // Explorer's StartupApproved format is undocumented. Decode only the two observed state bytes;
    // leave other values unknown rather than presenting a guess as Windows' decision.
    internal static StartupState DecodeApprovalState(byte[]? data)
    {
        if (data is not { Length: >= 4 } || data[1] != 0 || data[2] != 0 || data[3] != 0)
            return StartupState.Unknown;
        return data[0] switch
        {
            0x02 => StartupState.Enabled,
            0x03 => StartupState.Disabled,
            _ => StartupState.Unknown
        };
    }
}
