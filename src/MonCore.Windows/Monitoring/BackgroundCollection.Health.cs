using System.Globalization;

namespace MonCore.Windows.Monitoring;

public static partial class BackgroundCollection
{
    public static Task<(DateTimeOffset LastSample, bool CheckpointFailed)?> ReadHealthAsync(
        CancellationToken token) => ReadHealthAsync(HealthPath, token);

    internal static async Task<(DateTimeOffset LastSample, bool CheckpointFailed)?> ReadHealthAsync(
        string path, CancellationToken token)
    {
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 128, FileOptions.Asynchronous);
            if (file.Length is <= 0 or > 128) return null;
            using var reader = new StreamReader(file);
            return ParseHealth(await reader.ReadToEndAsync(token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (DateTimeOffset LastSample, bool CheckpointFailed)? ParseHealth(string value)
    {
        var parts = value.Split('|');
        return parts.Length == 2 &&
               DateTimeOffset.TryParseExact(parts[0], "O", CultureInfo.InvariantCulture,
                   DateTimeStyles.None, out var last) && bool.TryParse(parts[1], out var failed)
            ? (last, failed) : null;
    }
}
