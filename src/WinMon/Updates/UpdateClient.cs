using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;

// ReSharper disable StringLiteralTypo

namespace WinMon.Updates;

internal sealed class UpdateClient : IDisposable
{
    internal const string DesktopManifestName = "desktop-update-manifest.json";
    internal const string DesktopSignatureName = "desktop-update-manifest.sig";
    private static readonly TimeSpan DownloadStallTimeout = TimeSpan.FromSeconds(60);
    private readonly HttpClient _http;
    private readonly string _publicKey;
    private readonly string _root;
    private readonly Func<string?> _processPath;
    private readonly Func<string> _applicationBaseDirectory;
    private readonly Func<string, bool> _isInstalled;
    private readonly Func<string, long> _availableFreeSpace;
    private readonly TimeSpan _downloadStallTimeout;
    private string? _etag;
    private UpdateOffer? _cached;

    internal static string UpdateRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMon", "Updates");

    internal UpdateClient() : this(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }),
        UpdateRelease.ReadPublicKey(), UpdateRoot)
    {
    }

    internal UpdateClient(HttpClient http, string publicKey, string root, Func<string?>? processPath = null,
        Func<string>? applicationBaseDirectory = null, Func<string, bool>? isInstalled = null,
        Func<string, long>? availableFreeSpace = null, TimeSpan? downloadStallTimeout = null)
    {
        _http = http;
        _http.Timeout = TimeSpan.FromMinutes(15);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("WinMon/" + AppInfo.Version);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _publicKey = publicKey;
        _root = root;
        _processPath = processPath ?? (() => Environment.ProcessPath);
        _applicationBaseDirectory = applicationBaseDirectory ?? (() => AppContext.BaseDirectory);
        _isInstalled = isInstalled ?? UpdateInstallation.IsInstalled;
        _availableFreeSpace = availableFreeSpace ?? AvailableFreeSpace;
        _downloadStallTimeout = downloadStallTimeout ?? DownloadStallTimeout;
    }

    internal async Task<UpdateOffer?> CheckAsync(string currentVersion, CancellationToken cancellationToken)
    {
        UpdatePolicy.RequireGitHubUpdates();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, UpdateRelease.LatestReleaseUrl);
        if (_etag is not null) request.Headers.TryAddWithoutValidation("If-None-Match", _etag);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault
        switch (response.StatusCode)
        {
            case HttpStatusCode.NotModified:
                return _cached is not null && UpdateManifest.ParseVersion(_cached.Version) >
                    UpdateManifest.ParseVersion(currentVersion)
                        ? _cached
                        : null;
            case HttpStatusCode.NotFound:
                return null;
        }

        response.EnsureSuccessStatusCode();
        var offer = await UpdateRelease.ReadOfferAsync(_http, response, currentVersion, DesktopManifestName,
            _publicKey, "WinMon", timeout.Token).ConfigureAwait(false);
        if (offer is null) return null;
        _cached = offer;
        _etag = response.Headers.ETag?.ToString();
        return _cached;
    }

    internal async Task<PreparedUpdate> DownloadAsync(UpdateOffer offer, IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        UpdatePolicy.RequireGitHubUpdates();
        // Reverify before using cached metadata to select or execute an asset.
        var manifest = UpdateManifest.Verify(offer.ManifestBytes, offer.Signature, _publicKey, offer.Version);
        var target = _processPath() ??
                     throw new InvalidOperationException("Cannot find the running executable.");
        if (!Path.GetFileName(target).Equals("WinMon.exe", StringComparison.OrdinalIgnoreCase) ||
            File.Exists(Path.Combine(_applicationBaseDirectory(), "WinMon.dll")))
            throw new InvalidOperationException("Automatic updates require a published WinMon executable.");
        var installed = _isInstalled(target);
        var asset = installed ? manifest.Installer : manifest.Portable;
        var directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            if (_availableFreeSpace(Path.GetDirectoryName(Path.GetFullPath(target))!) <
                asset.Size * 4 + new FileInfo(target).Length)
                throw new IOException("Not enough disk space to update WinMon.");
            if (_availableFreeSpace(directory) < asset.Size * 4 + new FileInfo(target).Length)
                throw new IOException("Not enough staging space to download the update.");
            // Probe the destination before asking the application to exit.
            var probe = Path.Combine(Path.GetDirectoryName(target)!, ".winmon-update-" + Guid.NewGuid().ToString("N"));
            await using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1,
                             FileOptions.DeleteOnClose))
            {
            }

            var download = Path.Combine(directory, asset.Name);
            await UpdateRelease.DownloadAsync(_http, offer.Version, asset, download, _downloadStallTimeout, progress,
                cancellationToken).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(directory, "update-manifest.json"), offer.ManifestBytes,
                cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(directory, "update-manifest.sig"), offer.Signature,
                cancellationToken).ConfigureAwait(false);
            if (!installed)
                await ExtractExecutableAsync(download, Path.Combine(directory, "WinMon.exe"), offer.Version,
                    cancellationToken).ConfigureAwait(false);
            using var process = Process.GetCurrentProcess();
            var job = new UpdateJob(target, process.Id, process.StartTime.ToUniversalTime().Ticks, offer.Version,
                installed, Guid.NewGuid().ToString("N"));
            UpdateFiles.WriteJson(Path.Combine(directory, "job.json"), job);
            return new PreparedUpdate(directory);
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

    /// <summary>Downloads the pinned ResourceMon installer into a staging folder of its own.</summary>
    internal async Task<string> DownloadResourceMonAsync(IProgress<int>? progress, CancellationToken cancellationToken)
    {
        UpdatePolicy.RequireGitHubUpdates();
        // Without a job.json, a later start removes the folder if this one is interrupted.
        var directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ResourceMonBridge.Installer.Name);
        try
        {
            await UpdateRelease.DownloadAsync(_http, ResourceMonBridge.InstallerUrl, ResourceMonBridge.Installer, path,
                _downloadStallTimeout, progress, cancellationToken).ConfigureAwait(false);
            return path;
        }
        catch
        {
            DeleteStaged(path);
            throw;
        }
    }

    /// <summary>Removes the staging folder of a downloaded installer, if nothing holds it open.</summary>
    internal static void DeleteStaged(string installer)
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(installer)!, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    internal static async Task<bool> ExtractExecutableAsync(string archivePath, string destination, string version,
        CancellationToken cancellationToken, string executableName = "WinMon.exe", bool required = true)
    {
        if (executableName is not ("WinMon.exe" or "WinMon.Cli.exe" or "WinMon.Mcp.exe"))
            throw new ArgumentException("Unsupported update executable.", nameof(executableName));
        await using var archive = await ZipFile.OpenReadAsync(archivePath, cancellationToken);
        var entries = archive.Entries.Where(e => e.FullName == executableName).ToArray();
        if (!required && entries.Length == 0) return false;
        if (entries.Length != 1 || entries[0].Length <= 0 || entries[0].Length > UpdateManifest.MaximumAssetBytes)
            throw new InvalidDataException($"The portable archive must contain exactly one {executableName}.");
        await using (var input = await entries[0].OpenAsync(cancellationToken))
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
        {
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        }

        ValidateExecutableVersion(destination, version);
        return true;
    }

    internal static void ValidateExecutableVersion(string path, string version)
    {
        if (FileVersionInfo.GetVersionInfo(path).ProductVersion != version)
            throw new InvalidDataException("The executable version does not match the release.");
    }

    public void Dispose()
    {
        _http.Dispose();
    }

    /// <summary>Free bytes available to this user on the volume holding <paramref name="directory"/>.</summary>
    /// <remarks>DriveInfo rejects network share roots, so a portable copy on a share could never update.</remarks>
    internal static long AvailableFreeSpace(string directory)
    {
        // A UNC directory needs a trailing separator.
        var path = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        if (!GetDiskFreeSpaceExW(path, out var available, out _, out _))
            throw new IOException($"Cannot read free space for {directory}.", Marshal.GetHRForLastWin32Error());
        return (long)Math.Min(available, long.MaxValue);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string directory, out ulong freeBytesAvailable, out ulong totalBytes,
        out ulong totalFreeBytes);
}