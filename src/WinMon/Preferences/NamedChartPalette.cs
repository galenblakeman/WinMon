using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinMon.Preferences;

/// <summary>A user-named set of original chart colors.</summary>
public sealed record NamedChartPalette(Guid Id, string Name, CustomChartPalette Colors)
{
    internal const int MaxNameLength = 64;
    private static readonly Guid LegacyId = new("8af301de-5957-450e-90ef-46aaf16fad83");
    internal static StringComparer NameComparer => StringComparer.OrdinalIgnoreCase;
    internal string Selection => $"custom:{Id:D}";

    internal static string? NormalizeName(string? name)
    {
        var trimmed = name?.Trim();
        return trimmed is { Length: > 0 and <= MaxNameLength } && !trimmed.Any(char.IsControl)
            ? trimmed
            : null;
    }

    internal static string UniqueName(string name, HashSet<string> names)
    {
        var candidate = name;
        for (var number = 2; !names.Add(candidate); number++)
        {
            var suffix = FormattableString.Invariant($" ({number})");
            var length = Math.Min(name.Length, MaxNameLength - suffix.Length);
            if (char.IsHighSurrogate(name[length - 1])) length--;
            candidate = name[..length].TrimEnd() + suffix;
        }

        return candidate;
    }

    internal static (NamedChartPalette[] Palettes, string Selection) Load(MonitorPreferences preferences)
    {
        if (preferences.CustomPalettes is null && preferences.CustomPalette?.Normalize() is { } legacy)
        {
            var migrated = new NamedChartPalette(LegacyId, Strings.PaletteCustom, legacy);
            var selection = ChartPalettes.NormalizeSelection(preferences.ChartPalette, legacy);
            return ([migrated], selection == ChartPalettes.Custom ? migrated.Selection : selection);
        }

        var names = new HashSet<string>(NameComparer);
        var ids = new HashSet<Guid>();
        var palettes = new List<NamedChartPalette>();
        foreach (var entry in preferences.CustomPalettes ?? [])
        {
            if (entry is null || entry.Id == Guid.Empty || NormalizeName(entry.Name) is not { } name ||
                entry.Colors?.Normalize() is not { } colors || !ids.Add(entry.Id))
                continue;
            palettes.Add(entry with { Name = UniqueName(name, names), Colors = colors });
        }

        var selected = Find(palettes, preferences.ChartPalette)?.Selection ??
                       ChartPalettes.Normalize(preferences.ChartPalette);
        return (palettes.ToArray(), selected);
    }

    internal static NamedChartPalette? Find(IEnumerable<NamedChartPalette> palettes, string? selection)
    {
        return palettes.FirstOrDefault(entry => string.Equals(entry.Selection, selection?.Trim(),
            StringComparison.OrdinalIgnoreCase));
    }

    internal static (string Palette, CustomChartPalette? Colors) ForRendering(MonitorPreferences preferences)
    {
        var colors = preferences.CustomPalettes is { } palettes
            ? Find(palettes, preferences.ChartPalette)?.Colors
            : preferences.ChartPalette == ChartPalettes.Custom
                ? preferences.CustomPalette
                : null;
        return colors is null
            ? (ChartPalettes.Normalize(preferences.ChartPalette), null)
            : (ChartPalettes.Custom, colors);
    }
}

internal sealed class NamedChartPaletteCollectionConverter : JsonConverter<NamedChartPalette[]>
{
    public override NamedChartPalette[] Read(ref Utf8JsonReader reader, Type typeToConvert,
        JsonSerializerOptions options)
    {
        using var value = JsonDocument.ParseValue(ref reader);
        if (value.RootElement.ValueKind != JsonValueKind.Array) return [];
        var entries = new List<NamedChartPalette>();
        foreach (var item in value.RootElement.EnumerateArray())
            try
            {
                if (item.Deserialize<NamedChartPalette>(options) is { } entry) entries.Add(entry);
            }
            catch (JsonException)
            {
                // Preserve the other entries and unrelated settings.
            }

        return entries.ToArray();
    }

    public override void Write(Utf8JsonWriter writer, NamedChartPalette[] value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var entry in value) JsonSerializer.Serialize(writer, entry, options);
        writer.WriteEndArray();
    }
}