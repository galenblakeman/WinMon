namespace WinMon.Mcp;

internal static class ClaudeDiscovery
{
    internal static ExecutableResolution Resolve()
    {
        return Resolve(Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("USERPROFILE"),
            Environment.GetEnvironmentVariable("APPDATA"),
            Environment.GetEnvironmentVariable("LOCALAPPDATA"));
    }

    internal static ExecutableResolution Resolve(string? path, string? userProfile, string? appData,
        string? localAppData)
    {
        // .cmd goes before .ps1 so the logged command also works where script execution is restricted.
        var executable = ProcessRunner.FindOnPath("claude", path, [".exe", ".cmd", ".ps1"]) ??
                         ExistingFile(userProfile, @".local\bin\claude.exe") ??
                         ExistingFile(appData, @"npm\claude.cmd") ??
                         FindBundled(appData, localAppData);
        return new ExecutableResolution(executable, executable is null ? "Claude Code CLI not found." : null);
    }

    // Undocumented desktop app layout: claude-code\<version>\<hash>\claude.exe, or without <hash> in older builds.
    private static string? FindBundled(string? appData, string? localAppData)
    {
        // The packaged app uses Claude-Data, or Packages where Windows redirects its roaming data.
        // The unpackaged app uses the roaming folder directly.
        var dataFolders = Directories(Combine(localAppData, "Claude-Data"), "claude_*")
            .Concat(Directories(Combine(localAppData, "Packages"), "Claude_*")
                .Select(package => Path.Combine(package, @"LocalCache\Roaming\Claude")))
            .Append(Combine(appData, "Claude"));
        return dataFolders
            .SelectMany(data => Directories(Combine(data, "claude-code")))
            .Select(directory => (Directory: directory,
                Version: Version.TryParse(Path.GetFileName(directory), out var version) ? version : null))
            .Where(candidate => candidate.Version is not null)
            .SelectMany(candidate => Directories(candidate.Directory).Append(candidate.Directory)
                .Select(directory => (File: Path.Combine(directory, "claude.exe"), candidate.Version)))
            .Where(candidate => File.Exists(candidate.File))
            .OrderByDescending(candidate => candidate.Version)
            .ThenByDescending(candidate => File.GetLastWriteTimeUtc(candidate.File))
            .FirstOrDefault().File;
    }

    private static string? Combine(string? root, string relative)
    {
        return !string.IsNullOrEmpty(root) && Path.IsPathFullyQualified(root) ? Path.Combine(root, relative) : null;
    }

    private static string? ExistingFile(string? root, string relative)
    {
        return Combine(root, relative) is { } file && File.Exists(file) ? file : null;
    }

    private static string[] Directories(string? parent, string pattern = "*")
    {
        try
        {
            return parent is null ? [] : Directory.GetDirectories(parent, pattern);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
