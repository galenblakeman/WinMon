namespace MonCore.Monitoring;

/// <summary>Replaces a file only after its new contents reach the disk, so a crash never leaves it cut short.</summary>
/// <remarks>
/// The temporary file is a sibling named <c>path.guid.tmp</c>, or <c>.name.guid.tmp</c> when hidden; cleanup code
/// elsewhere matches both names, so keep them.
/// </remarks>
internal static class AtomicFile
{
    internal static void Write(string path, Action<FileStream> write, bool overwrite = true, bool hidden = false)
    {
        var temporary = TemporaryPath(path, hidden);
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                write(file);
                file.Flush(true);
            }

            File.Move(temporary, path, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <param name="create">Creates the temporary file, for callers that must set its permissions at creation.</param>
    internal static async Task WriteAsync(string path, Func<FileStream, Task> write,
        CancellationToken token = default, Func<string, FileStream>? create = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = TemporaryPath(path, false);
        try
        {
            await using (var file = create?.Invoke(temporary) ?? new FileStream(temporary, FileMode.CreateNew,
                             FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await write(file).ConfigureAwait(false);
                file.Flush(true);
            }

            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static string TemporaryPath(string path, bool hidden)
    {
        return hidden
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp")
            : path + "." + Guid.NewGuid().ToString("N") + ".tmp";
    }
}
