using System.Globalization;

namespace WinMon.Cli;

// Only this command's completed filenames participate in retention. Number them under a directory
// lock so restart and wall-clock changes cannot reorder or overwrite earlier publications.
internal sealed class RetainedIncidentFolder : IDisposable
{
    private const string Prefix = "WinMon-cli-incident-";
    private const string Extension = ".wmincident";
    private const int SharingViolation = unchecked((int)0x80070020);
    private readonly string _path;
    private readonly int _keep;
    private readonly FileStream _lock;
    private readonly LinkedList<string> _retained;
    private readonly Action? _warn;
    private bool _pruneDeferred;
    private long _sequence;

    internal RetainedIncidentFolder(string path, int keep, Action? warn = null)
    {
        _path = path;
        _keep = keep;
        _warn = warn;
        _lock = new FileStream(Path.Combine(path, ".winmon-cli-incident.lock"),
            FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        try
        {
            var options = new EnumerationOptions
                { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            var existing = Directory.EnumerateFiles(path, Prefix + "*" + Extension, options)
                .Select(file => (Path: file, Sequence: Sequence(file)))
                .Where(file => file.Sequence > 0)
                .OrderBy(file => file.Sequence)
                .ThenBy(file => file.Path, StringComparer.Ordinal)
                .ToArray();
            _sequence = existing.LastOrDefault().Sequence;
            _retained = new LinkedList<string>(existing.Select(file => file.Path));
            Prune();
        }
        catch
        {
            _lock.Dispose();
            throw;
        }
    }

    internal string NextPath()
    {
        return Path.Combine(_path, string.Create(CultureInfo.InvariantCulture,
            $"{Prefix}{checked(++_sequence):D19}-{Guid.NewGuid():N}{Extension}"));
    }

    internal void Retain(string path)
    {
        _retained.AddLast(path);
        Prune();
    }

    internal void Prune()
    {
        var deferred = false;
        var oldest = _retained.First;
        for (var expired = _retained.Count - _keep; expired > 0 && oldest is not null; expired--)
        {
            var next = oldest.Next;
            try
            {
                File.Delete(oldest.Value);
                _retained.Remove(oldest);
            }
            catch (IOException exception) when (exception.HResult == SharingViolation)
            {
                deferred = true;
            }

            oldest = next;
        }

        if (deferred && !_pruneDeferred) _warn?.Invoke();
        _pruneDeferred = deferred;
    }

    private static long Sequence(string path)
    {
        var name = Path.GetFileName(path).AsSpan();
        const int sequenceLength = 19;
        const int identifierLength = 32;
        const int separator = sequenceLength + 1;
        if (name.Length != Prefix.Length + separator + identifierLength + Extension.Length ||
            !name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(Extension, StringComparison.Ordinal))
            return 0;
        var key = name[Prefix.Length..^Extension.Length];
        return key[sequenceLength] == '-' && Guid.TryParseExact(key[separator..], "N", out _) &&
               long.TryParse(key[..sequenceLength], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : 0;
    }

    public void Dispose()
    {
        _lock.Dispose();
    }
}
