using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace WinMon.Monitoring;

internal enum StartupSource { UserRun, MachineRun, UserFolder, MachineFolder }

internal sealed record StartupEntry(string Name, StartupSource Source, string Command, string Location);
internal sealed record StartupInventoryResult(IReadOnlyList<StartupEntry> Entries, bool Complete);

internal static class StartupInventory
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";

    internal static StartupInventoryResult Read()
    {
        var entries = new List<StartupEntry>();
        var complete = ReadRun(Registry.CurrentUser, StartupSource.UserRun, entries);
        complete &= ReadRun(Registry.LocalMachine, StartupSource.MachineRun, entries);
        complete &= ReadRun(Registry.LocalMachine, StartupSource.MachineRun, entries, Run32Path);
        complete &= ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupSource.UserFolder, entries);
        complete &= ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupSource.MachineFolder, entries);
        return new StartupInventoryResult(
            entries.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), complete);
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
                entries.Add(new StartupEntry(name, source, command, $"{hive.Name}\\{path}"));
            }
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private static bool ReadFolder(string path, StartupSource source, List<StartupEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path))
                entries.Add(new StartupEntry(Path.GetFileNameWithoutExtension(file), source, file, path));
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
}
