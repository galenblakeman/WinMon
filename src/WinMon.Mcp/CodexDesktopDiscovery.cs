using System.Text;
using System.Text.Json;

namespace WinMon.Mcp;

internal static class CodexDesktopDiscovery
{
    private const string PackageFamily = "OpenAI.Codex_2p2nqsd0c76g0";
    private const string PackageQuery = """
        $ErrorActionPreference = 'Stop'
        $env:PSModulePath = "$PSHOME\Modules"
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        Import-Module "$PSHOME\Modules\Appx\Appx.psd1"
        $packages = @(Appx\Get-AppxPackage -Name OpenAI.Codex -PackageTypeFilter Main | ForEach-Object {
            [pscustomobject]@{
                Family = $_.PackageFamilyName
                Status = [string]$_.Status
                SignatureKind = [string]$_.SignatureKind
                IsDevelopmentMode = $_.IsDevelopmentMode
                InstallLocation = $_.InstallLocation
            }
        })
        ConvertTo-Json -InputObject $packages -Compress
        """;

    private sealed record Package(string? Family, string? Status, string? SignatureKind,
        bool? IsDevelopmentMode, string? InstallLocation);

    internal static ExecutableResolution Resolve()
    {
        return Resolve(QueryCurrentUserPackages, File.GetAttributes);
    }

    private static ProcessResult QueryCurrentUserPackages()
    {
        // Get-AppxPackage without -AllUsers or -User uses the invoking user's registrations.
        var startInfo = ProcessRunner.CreateStartInfo(ProcessRunner.WindowsPowerShellPath,
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", PackageQuery]);
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        return ProcessRunner.RunProcess(startInfo);
    }

    internal static ExecutableResolution Resolve(Func<ProcessResult> query, Func<string, FileAttributes> getAttributes)
    {
        var result = query();
        if (result.ExitCode != 0)
            return new ExecutableResolution(null, "The current user's Codex Desktop package query failed. " +
                (result.Diagnostic ?? $"PowerShell exit {result.ExitCode}."));

        Package?[]? packages;
        try
        {
            packages = JsonSerializer.Deserialize<Package?[]>(result.Output);
        }
        catch (JsonException)
        {
            packages = null;
        }

        if (packages is null || packages.Any(package => package?.Family is null))
            return new ExecutableResolution(null, "The Codex Desktop package query returned invalid data.");

        var matching = packages.OfType<Package>().Where(package =>
            string.Equals(package.Family, PackageFamily, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matching.Length == 0)
            return new ExecutableResolution(null,
                "Codex was not found on PATH and the current user has no registered OpenAI.Codex package.");

        var healthy = matching.Where(package => package is
            { Status: "Ok", SignatureKind: "Store", IsDevelopmentMode: false }).ToArray();
        if (healthy.Length == 0)
            return new ExecutableResolution(null, "The current user has no healthy Store-signed Codex Desktop package.");
        if (healthy.Length > 1)
            return new ExecutableResolution(null, "Multiple healthy Codex Desktop packages are registered for the current user.");

        return ResolveBundledCli(healthy[0].InstallLocation, getAttributes);
    }

    private static ExecutableResolution ResolveBundledCli(string? location, Func<string, FileAttributes> getAttributes)
    {
        const string invalidLocation = "The registered Codex Desktop package has an invalid install location.";
        try
        {
            if (string.IsNullOrWhiteSpace(location) || !Path.IsPathFullyQualified(location) ||
                Path.GetPathRoot(location) is not [_, ':', '\\'])
                return new ExecutableResolution(null, invalidLocation);

            var root = Path.GetFullPath(location);
            var app = Path.Combine(root, "app");
            var resources = Path.Combine(app, "resources");
            var executable = Path.Combine(resources, "codex.exe");
            foreach (var directory in new[] { root, app, resources })
            {
                if ((getAttributes(directory) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) !=
                    FileAttributes.Directory)
                    return new ExecutableResolution(null, "The bundled Codex CLI path contains an invalid directory.");
            }

            return (getAttributes(executable) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0
                ? new ExecutableResolution(executable)
                : new ExecutableResolution(null, "The bundled Codex CLI is not a regular file.");
        }
        catch (ArgumentException)
        {
            return new ExecutableResolution(null, invalidLocation);
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new ExecutableResolution(null, "The bundled Codex CLI is missing from app\\resources\\codex.exe.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ExecutableResolution(null,
                $"The bundled Codex CLI path could not be accessed (HRESULT 0x{ex.HResult:X8}).");
        }
    }
}
