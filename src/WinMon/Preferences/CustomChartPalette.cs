using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinMon.Preferences;

/// <summary>The user’s original colors before adjustment for the active appearance.</summary>
public sealed record CustomChartPalette(
    string Cpu,
    string Memory,
    string Disk,
    string Network,
    string Gpu,
    string SecondDisk,
    string Temperature)
{
    internal string[] ResourceColors()
    {
        return [Cpu, Memory, Disk, Network, Gpu, SecondDisk];
    }

    internal static bool IsHexColor(string? value)
    {
        return value is { Length: 7 } && value[0] == '#' &&
               value.AsSpan(1).IndexOfAnyExcept("0123456789ABCDEFabcdef") < 0;
    }

    internal static CustomChartPalette FromColors(IReadOnlyList<string> colors)
    {
        return new CustomChartPalette(
            colors[0], colors[1], colors[2], colors[3], colors[4], colors[5], colors[6]);
    }

    internal CustomChartPalette? Normalize()
    {
        string[] colors = [.. ResourceColors(), Temperature];
        return colors.All(IsHexColor) ? FromColors(colors.Select(color => color.ToUpperInvariant()).ToArray()) : null;
    }
}

// Isolate a malformed custom palette from the rest of the settings file.
internal sealed class CustomChartPaletteConverter : JsonConverter<CustomChartPalette>
{
    public override CustomChartPalette? Read(ref Utf8JsonReader reader, Type typeToConvert,
        JsonSerializerOptions options)
    {
        using var value = JsonDocument.ParseValue(ref reader);
        try
        {
            return value.RootElement.Deserialize<CustomChartPalette>(options)?.Normalize();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, CustomChartPalette value, JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(writer, value, options);
    }
}