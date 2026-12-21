using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using Microsoft.Win32;
using WinMon.Resources;

namespace WinMon.Updates;

/// <summary>Explicit signed update commands for standalone WinMon tools.</summary>
internal static class ToolUpdateCommand
{
    private static readonly TimeSpan InstallerRetention = TimeSpan.FromDays(7);
    private const string InstallerSuffix = "-Setup-x64.exe";

    internal static async Task<int> RunAsync(ToolUpdateProduct product, ToolUpdateAction action, TextWriter output,
        TextWriter error, CancellationToken cancellationToken, ToolUpdateDependencies? dependencies = null)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        dependencies ??= new ToolUpdateDependencies();
        try
        {
            if (!UpdatePolicy.GitHubUpdatesEnabled)
            {
                await error.WriteLineAsync(Strings.ToolUpdateStore).ConfigureAwait(false);
                return 1;
            }

            UpdatePolicy.RequireGitHubUpdates();
            cancellationToken.ThrowIfCancellationRequested();
            if (action == ToolUpdateAction.Install)
                PruneInstallers(product, StagingRoot(product, dependencies), cancellationToken);
            using var http = dependencies.CreateHttpClient();
            var current = CurrentVersion();
            var offer = await CheckAsync(product, current, http,
                dependencies.PublicKey ?? UpdateRelease.ReadPublicKey(), cancellationToken).ConfigureAwait(false);
            if (offer is null)
            {
                await output.WriteLineAsync(string.Format(Strings.ToolUpdateCurrent, product.DisplayName, current))
                    .ConfigureAwait(false);
                return 0;
            }

            await output.WriteLineAsync(string.Format(Strings.ToolUpdateAvailable, product.DisplayName, offer.Version,
                    current))
                .ConfigureAwait(false);
            if (action == ToolUpdateAction.Check) return 0;

            var installed = IsInstalled(product, dependencies.ProcessPath(), dependencies);
            var asset = installed ? offer.Manifest.Installer : offer.Manifest.Portable;
            var downloaded = await DownloadAsync(product, offer.Version, asset, http, dependencies, cancellationToken)
                .ConfigureAwait(false);
            if (!installed)
            {
                // shortcut: portable copies receive a ZIP; add a detached helper for in-place replacement.
                await output.WriteLineAsync(string.Format(Strings.ToolUpdatePortableDownloaded, downloaded))
                    .ConfigureAwait(false);
                return 0;
            }

            bool started;
            try
            {
                started = dependencies.StartInstaller(new ProcessStartInfo(downloaded) { UseShellExecute = true });
            }
            catch
            {
                TryDelete(Path.GetDirectoryName(downloaded)!);
                throw;
            }

            if (!started)
            {
                TryDelete(Path.GetDirectoryName(downloaded)!);
                throw new InvalidOperationException("Could not start the update installer.");
            }

            await output.WriteLineAsync(string.Format(Strings.ToolUpdateInstallerStarted, product.DisplayName))
                .ConfigureAwait(false);
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 130;
        }
        catch (Exception exception)
        {
            await error.WriteLineAsync(string.Format(Strings.ToolUpdateFailed, exception.Message))
                .ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<UpdateOffer?> CheckAsync(ToolUpdateProduct product, string current, HttpClient http,
        string publicKey, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, UpdateRelease.LatestReleaseUrl);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await UpdateRelease.ReadOfferAsync(http, response, current, product.ManifestName, publicKey,
            product.AssetStem, timeout.Token).ConfigureAwait(false);
    }

    private static async Task<string> DownloadAsync(ToolUpdateProduct product, string version, UpdateAsset asset,
        HttpClient http,
        ToolUpdateDependencies dependencies, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(StagingRoot(product, dependencies), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, asset.Name);
        try
        {
            using var totalTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            totalTimeout.CancelAfter(dependencies.DownloadTimeout);
            await UpdateRelease.DownloadAsync(http, version, asset, path, dependencies.DownloadStallTimeout, null,
                totalTimeout.Token).ConfigureAwait(false);
            return path;
        }
        catch
        {
            try
            {
                Directory.Delete(directory, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            throw;
        }
    }

    private static string StagingRoot(ToolUpdateProduct product, ToolUpdateDependencies dependencies)
    {
        return dependencies.StagingRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinMon", product.AssetStem, "Updates");
    }

    private static void PruneInstallers(ToolUpdateProduct product, string root, CancellationToken cancellationToken)
    {
        var cutoff = DateTime.UtcNow - InstallerRetention;
        var prefix = product.AssetStem + "-";
        try
        {
            var staging = new DirectoryInfo(root);
            if (!staging.Exists || staging.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var folder in staging.EnumerateDirectories())
            {
                cancellationToken.ThrowIfCancellationRequested();
                PruneInstallerFolder(folder, prefix, cutoff);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void PruneInstallerFolder(DirectoryInfo folder, string prefix, DateTime cutoff)
    {
        try
        {
            if (!Guid.TryParseExact(folder.Name, "N", out _) ||
                folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            var removedInstaller = false;
            foreach (var file in folder.EnumerateFiles(prefix + "*" + InstallerSuffix))
            {
                if (!IsVersionedInstaller(file.Name, prefix) || file.LastWriteTimeUtc >= cutoff ||
                    file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                file.Delete();
                removedInstaller = true;
            }

            if (removedInstaller && !folder.EnumerateFileSystemInfos().Any()) folder.Delete();
        }
        catch (IOException)
        {
        } // A running installer or another invocation can hold the file.
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool IsVersionedInstaller(string name, string prefix)
    {
        if (!name.StartsWith(prefix, StringComparison.Ordinal) ||
            !name.EndsWith(InstallerSuffix, StringComparison.Ordinal) ||
            name.Length <= prefix.Length + InstallerSuffix.Length) return false;
        var versionText = name.AsSpan(prefix.Length, name.Length - prefix.Length - InstallerSuffix.Length);
        return Version.TryParse(versionText, out var version) && version.Build >= 0 && version.Revision < 0;
    }

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool IsInstalled(ToolUpdateProduct product, string? executable, ToolUpdateDependencies dependencies)
    {
        if (dependencies.IsInstalled is not null) return dependencies.IsInstalled(product, executable);
        if (string.IsNullOrWhiteSpace(executable)) return false;
        using var key =
            Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{product.UninstallKey}_is1");
        if (key?.GetValue("InstallLocation") is not string directory || string.IsNullOrWhiteSpace(directory))
            return false;
        try
        {
            return Path.GetFullPath(Path.Combine(directory, product.ExecutableName))
                .Equals(Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException
                                              or PathTooLongException)
        {
            return false;
        }
    }

    private static string CurrentVersion()
    {
        return Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
    }
}

internal enum ToolUpdateAction
{
    Check,
    Install
}

internal sealed record ToolUpdateProduct(
    string DisplayName,
    string AssetStem,
    string ManifestName,
    string ExecutableName,
    string UninstallKey)
{
    internal string SignatureName => Path.ChangeExtension(ManifestName, ".sig");

    internal static ToolUpdateProduct Cli { get; } = new("WinMon CLI", "WinMon-Cli", "cli-update-manifest.json",
        "WinMon.Cli.exe", "{8C69DAA2-DA6F-4952-BBE8-8AD1FDC6E2B9}");

    internal static ToolUpdateProduct Mcp { get; } = new("WinMon MCP", "WinMon-Mcp", "mcp-update-manifest.json",
        "WinMon.Mcp.exe", "{9A78FCFC-CCEE-4D67-9FFB-CA1DA6E1DDE0}");
}

internal sealed class ToolUpdateDependencies
{
    internal HttpMessageHandler? Handler { get; init; }
    internal string? PublicKey { get; init; }
    internal string? StagingRoot { get; init; }
    internal TimeSpan DownloadTimeout { get; init; } = TimeSpan.FromMinutes(15);
    internal TimeSpan DownloadStallTimeout { get; init; } = TimeSpan.FromSeconds(60);
    internal Func<string?> ProcessPath { get; init; } = () => Environment.ProcessPath;
    internal Func<ToolUpdateProduct, string?, bool>? IsInstalled { get; init; }

    internal Func<ProcessStartInfo, bool> StartInstaller { get; init; } =
        startInfo => Process.Start(startInfo) is not null;

    internal HttpClient CreateHttpClient()
    {
        var client = new HttpClient(Handler ?? new HttpClientHandler { AllowAutoRedirect = false }, Handler is null)
            { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WinMon/" +
                                                        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3));
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}