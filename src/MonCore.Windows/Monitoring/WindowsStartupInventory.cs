using Microsoft.Win32;

namespace MonCore.Windows.Monitoring;

public enum WindowsStartupSource { UserRun, MachineRun, UserFolder, MachineFolder }
public enum WindowsStartupState { Enabled, Disabled, Unknown }

/// <summary>Local registration only. Command and location are private and must not be sent to diagnostic clients.</summary>
public sealed record WindowsStartupRegistration(string Name, WindowsStartupSource Source, string Command,
    string Location, WindowsStartupState State);

public sealed record WindowsStartupInventoryResult(WindowsStartupRegistration[] Entries, bool Complete);

public static class WindowsStartupInventory
{
    public const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovalPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static WindowsStartupInventoryResult Read()
    {
        var entries = new List<WindowsStartupRegistration>();
        var complete = ReadRun(Registry.CurrentUser, WindowsStartupSource.UserRun, entries);
        complete &= ReadRun(Registry.LocalMachine, WindowsStartupSource.MachineRun, entries);
        complete &= ReadRun(Registry.LocalMachine, WindowsStartupSource.MachineRun, entries, Run32Path);
        complete &= ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Registry.CurrentUser, WindowsStartupSource.UserFolder, entries);
        complete &= ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Registry.LocalMachine, WindowsStartupSource.MachineFolder, entries);
        return new(entries.ToArray(), complete);
    }

    public static bool ReadRun(RegistryKey hive, WindowsStartupSource source, List<WindowsStartupRegistration> entries,
        string path = RunPath)
    {
        try
        {
            using var key = hive.OpenSubKey(path, false);
            if (key is null) return true;
            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is not string command || string.IsNullOrWhiteSpace(command)) continue;
                entries.Add(new(name, source, command, $"{hive.Name}\\{path}",
                    ReadApprovalState(hive, path == Run32Path ? "Run32" : "Run", name)));
            }
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    public static bool ReadFolder(string path, RegistryKey hive, WindowsStartupSource source,
        List<WindowsStartupRegistration> entries)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path))
            {
                if (Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                entries.Add(new(Path.GetFileNameWithoutExtension(file), source, file, path,
                    ReadApprovalState(hive, "StartupFolder", Path.GetFileName(file))));
            }
            return true;
        }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private static WindowsStartupState ReadApprovalState(RegistryKey hive, string category, string name)
    {
        try
        {
            using var approval = hive.OpenSubKey(ApprovalPath + category, false);
            if (approval is null || !approval.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
                return WindowsStartupState.Enabled;
            return DecodeApprovalState(approval.GetValue(name) as byte[]);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return WindowsStartupState.Unknown;
        }
    }

    // Explorer's StartupApproved format is undocumented; leave unknown byte patterns unknown.
    public static WindowsStartupState DecodeApprovalState(byte[]? data) =>
        data is not { Length: >= 4 } || data[1] != 0 || data[2] != 0 || data[3] != 0
            ? WindowsStartupState.Unknown : data[0] switch
            {
                0x02 => WindowsStartupState.Enabled,
                0x03 => WindowsStartupState.Disabled,
                _ => WindowsStartupState.Unknown
            };
}
