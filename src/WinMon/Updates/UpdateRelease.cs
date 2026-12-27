using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace WinMon.Updates;

/// <summary>Signed GitHub release reads shared by the desktop updater and the standalone tools.</summary>
internal static class UpdateRelease
{
    internal const string LatestReleaseUrl = "https://api.github.com/repos/galenblakeman/WinMon/releases/latest";

    /// <summary>The embedded update signing key, or empty when the build has none, so verification fails closed.</summary>
    internal static string ReadPublicKey()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("WinMon.UpdatePublicKey");
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Reads a latest-release reply and returns the newer stable release with its verified manifest.</summary>
    internal static async Task<UpdateOffer?> ReadOfferAsync(HttpClient http, HttpResponseMessage response,
        string currentVersion, string manifestName, string publicKey, string assetStem, CancellationToken token)
    {
        using var document =
            JsonDocument.Parse(await ReadBoundedAsync(response, 1024 * 1024, token).ConfigureAwait(false));
        var release = document.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        var version = tag.StartsWith('v') ? tag[1..] : tag;
        if (UpdateManifest.ParseVersion(version) <= UpdateManifest.ParseVersion(currentVersion)) return null;
        var names = release.GetProperty("assets").EnumerateArray().Select(a => a.GetProperty("name").GetString() ?? "")
            .ToHashSet(StringComparer.Ordinal);
        var signatureName = Path.ChangeExtension(manifestName, ".sig");
        if (!names.Contains(manifestName) || !names.Contains(signatureName))
            throw new InvalidDataException("This release is not configured for verified updates.");
        using var manifestResponse =
            await GetAsync(http, AssetUrl(version, manifestName), token).ConfigureAwait(false);
        var bytes = await ReadBoundedAsync(manifestResponse, 65536, token).ConfigureAwait(false);
        using var signatureResponse =
            await GetAsync(http, AssetUrl(version, signatureName), token).ConfigureAwait(false);
        var signature =
            Encoding.UTF8.GetString(await ReadBoundedAsync(signatureResponse, 4096, token).ConfigureAwait(false));
        var manifest = UpdateManifest.Verify(bytes, signature, publicKey, version, assetStem);
        if (!names.Contains(manifest.Portable.Name) || !names.Contains(manifest.Installer.Name))
            throw new InvalidDataException("Incomplete release assets.");
        return new UpdateOffer(version, new Uri($"https://github.com/galenblakeman/WinMon/releases/tag/v{version}"),
            manifest, bytes, signature);
    }

    /// <summary>Streams a release asset into a new file, then checks its signed size and hash.</summary>
    internal static Task DownloadAsync(HttpClient http, string version, UpdateAsset asset, string path,
        TimeSpan stallTimeout, IProgress<int>? progress, CancellationToken token)
    {
        return DownloadAsync(http, AssetUrl(version, asset.Name), asset, path, stallTimeout, progress, token);
    }

    /// <summary>Streams a trusted asset from a GitHub address into a new file, then checks its size and hash.</summary>
    internal static async Task DownloadAsync(HttpClient http, Uri url, UpdateAsset asset, string path,
        TimeSpan stallTimeout, IProgress<int>? progress, CancellationToken token)
    {
        using (var response = await GetAsync(http, url, token).ConfigureAwait(false))
        {
            if (response.Content.Headers.ContentLength is { } length && length != asset.Size)
                throw new InvalidDataException("Unexpected download size.");
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            // HttpClient.Timeout ends with the headers, so a body read that stalls needs its own deadline.
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(token);
            stalled.CancelAfter(stallTimeout);
            while ((read = await input.ReadAsync(buffer, stalled.Token).ConfigureAwait(false)) > 0)
            {
                stalled.CancelAfter(stallTimeout);
                total += read;
                if (total > asset.Size) throw new InvalidDataException("Download exceeds the expected size.");
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                progress?.Report((int)(total * 100 / asset.Size));
            }

            await output.FlushAsync(token).ConfigureAwait(false);
        }

        await UpdateManifest.VerifyFileAsync(path, asset, token).ConfigureAwait(false);
    }

    private static Uri AssetUrl(string version, string name)
    {
        return new Uri($"https://github.com/galenblakeman/WinMon/releases/download/v{version}/{name}");
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient http, Uri url, CancellationToken token)
    {
        for (var redirects = 0; redirects < 6; redirects++)
        {
            if (url.Scheme != "https" || !(url.Host is "github.com" or "api.github.com" ||
                                           url.Host.EndsWith(".githubusercontent.com",
                                               StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Unexpected update download location.");
            var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                url = location.IsAbsoluteUri ? location : new Uri(url, location);
                response.Dispose();
                continue;
            }

            try
            {
                response.EnsureSuccessStatusCode();
                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }

        throw new HttpRequestException("Too many update redirects.");
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, int limit, CancellationToken token)
    {
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (output.Length + read > limit) throw new InvalidDataException("Update metadata exceeds its size limit.");
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }
}
