using System.Text.Json;
using Microsoft.Win32;

namespace WinMon.Updates;

internal sealed record UpdateJob(
    string Target,
    int ParentId,
    long ParentStartTicks,
    string Version,
    bool Installed,
    string Token,
    bool? CliExisted = null,
    bool? McpExisted = null);

internal sealed record UpdateState(string Status, string? Error = null);

internal static class UpdateFiles
{
    internal static void WriteJson<T>(string path, T value)
    {
        using var journalLock = LockJournal(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value));
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static FileStream LockJournal(string path)
    {
        var deadline = Environment.TickCount64 + 10000;
        while (true)
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(25);
            }
    }

    internal static T ReadJson<T>(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<T>(stream) ?? throw new InvalidDataException("Invalid update transaction.");
    }

    internal static string ValidateDirectory(string directory, string? root = null)
    {
        var full = Path.GetFullPath(directory);
        if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(root ?? UpdateClient.UpdateRoot),
                StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(Path.GetFileName(full), "N", out _) ||
            (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Invalid update staging directory.");
        return full;
    }

    internal static string BackupPath(UpdateJob job)
    {
        return Path.Combine(Path.GetDirectoryName(job.Target)!,
            "." + Path.GetFileNameWithoutExtension(job.Target) + "-" + job.Token + ".backup.exe");
    }

    internal static string StagedPath(UpdateJob job)
    {
        return Path.Combine(Path.GetDirectoryName(job.Target)!,
            "." + Path.GetFileNameWithoutExtension(job.Target) + "-" + job.Token + ".new.exe");
    }

    internal static UpdateJob CliJob(UpdateJob job)
    {
        return job with { Target = Path.Combine(Path.GetDirectoryName(job.Target)!, "WinMon.Cli.exe") };
    }

    internal static UpdateJob McpJob(UpdateJob job)
    {
        return job with { Target = Path.Combine(Path.GetDirectoryName(job.Target)!, "WinMon.Mcp.exe") };
    }
}

internal static class UpdateInstallation
{
    internal const string RegistryPath =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{D736D24F-6A1E-4FD4-AC66-790F93DC61B4}_is1";

    internal static bool IsInstalled(string target)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
        return MatchesInstallDirectory(target, key?.GetValue("InstallLocation") as string);
    }

    internal static bool MatchesInstallDirectory(string target, string? registeredDirectory)
    {
        return !string.IsNullOrWhiteSpace(registeredDirectory) && string.Equals(
            Path.GetDirectoryName(Path.GetFullPath(target))?.TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(registeredDirectory).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }
}

internal static class PortableUpdate
{
    internal static void Apply(string staged, string target, string backup)
    {
        // All three paths must share a directory/volume. Never delete the old executable first.
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(staged)),
                Path.GetDirectoryName(Path.GetFullPath(target)), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(Path.GetFullPath(backup)),
                Path.GetDirectoryName(Path.GetFullPath(target)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Replacement files must share the application directory.");
        File.Replace(staged, target, backup);
    }

    internal static void Restore(string target, string backup)
    {
        if (File.Exists(target)) File.Replace(backup, target, null);
        else File.Move(backup, target);
    }

    /// <summary>Put the original back when a replacement stopped after moving it to the backup name.</summary>
    /// <remarks>ReplaceFile can fail with ERROR_UNABLE_TO_MOVE_REPLACEMENT_2 after renaming the original, leaving
    /// no executable at the target. Returns whether it restored one.</remarks>
    internal static bool RecoverIncompleteReplace(string target, string backup)
    {
        if (File.Exists(target) || !File.Exists(backup)) return false;
        File.Move(backup, target);
        return true;
    }
}