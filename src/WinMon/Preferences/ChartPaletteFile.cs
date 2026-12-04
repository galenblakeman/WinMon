using System.Text.Json;

namespace WinMon.Preferences;

internal static class ChartPaletteFile
{
    internal const string Extension = ".winmon-palettes.json";
    internal const int MaxFileBytes = 1024 * 1024;
    private const string Format = "winmon.chart-palettes";
    private const int Version = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    internal static NamedChartPalette[] Read(string path, IEnumerable<NamedChartPalette> existing)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = stream.Length;
        if (length > MaxFileBytes) throw Error(Strings.PaletteFileTooLarge);
        var bytes = new byte[length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw Error(Strings.PaletteFileInvalid);
        ReadOnlySpan<byte> json = bytes;
        if (json.StartsWith("\uFEFF"u8)) json = json[3..];

        Document? document;
        try
        {
            document = JsonSerializer.Deserialize<Document>(json, Options);
        }
        catch (JsonException)
        {
            throw Error(Strings.PaletteFileInvalid);
        }

        if (document?.Format != Format) throw Error(Strings.PaletteFileInvalid);
        if (document.Version != Version) throw Error(Strings.PaletteFileVersion);
        if (document.Palettes is not { Length: > 0 } entries) throw Error(Strings.PaletteFileInvalid);

        var names = existing.Select(entry => entry.Name).ToHashSet(NamedChartPalette.NameComparer);
        var imported = new NamedChartPalette[entries.Length];
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            if (NamedChartPalette.NormalizeName(entry?.Name) is not { } name ||
                entry?.Colors?.Normalize() is not { } colors)
                throw Error(Strings.Format(Strings.PaletteFileInvalidEntry, index + 1));

            imported[index] = new NamedChartPalette(Guid.NewGuid(), NamedChartPalette.UniqueName(name, names), colors);
        }

        return imported;
    }

    internal static void Write(string path, IReadOnlyList<NamedChartPalette> palettes)
    {
        var document = new Document(Format, Version,
            palettes.Select(entry => new Entry(entry.Name, entry.Colors)).ToArray());
        var json = JsonSerializer.SerializeToUtf8Bytes(document, Options);
        if (json.Length > MaxFileBytes) throw Error(Strings.PaletteExportTooLarge);

        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(json);
            }

            File.Move(temporary, path, true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static InvalidDataException Error(string message)
    {
        return new InvalidDataException(message);
    }

    private sealed record Document(string? Format, int Version, Entry?[]? Palettes);

    private sealed record Entry(string? Name, CustomChartPalette? Colors);
}