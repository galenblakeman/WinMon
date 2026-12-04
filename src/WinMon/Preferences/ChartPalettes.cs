// Exact stored layout values and channels returned by Max require exact comparison.
// ReSharper disable CompareOfFloatsByEqualityOperator

using System.Windows.Media;

namespace WinMon.Preferences;

/// <summary>Curated resource colors, in CPU, memory, disk, network, GPU, second-disk order.</summary>
internal static class ChartPalettes
{
    internal const string Custom = "Custom";

    private sealed record PaletteDefinition(
        string Name,
        string DisplayKey,
        string[] Dark,
        string[]? Light,
        string DarkTemperature,
        string LightTemperature,
        string? DescriptionKey = null);

    private static readonly PaletteDefinition[] Definitions =
    [
        new("Classic", nameof(Strings.PaletteClassic),
            ["#73FF35", "#4285FF", "#FF773D", "#9B4DCA", "#00F0C8", "#FFD044"],
            ["#36751B", "#1469B5", "#B8461B", "#9B4DCA", "#007B83", "#876300"], "#A18CFF", "#7439B3"),
        new("Ocean", nameof(Strings.PaletteOcean),
            ["#55CFFF", "#B0A0FF", "#FFAE70", "#FF89B5", "#60E0BD", "#E5D66A"],
            ["#006C96", "#6745A5", "#9E4810", "#A02E62", "#08765C", "#776600"], "#B779FF", "#8C3A9B"),
        new("Colorblind", nameof(Strings.PaletteColorblind),
            ["#56B4E9", "#E69F00", "#F0E442", "#CC79A7", "#3DCCA2", "#FF8053"],
            ["#0173B3", "#A8733B", "#908000", "#8C356B", "#0A7A59", "#973B00"], "#D8A3FF", "#8C3A9B"),
        // This palette clears plots at 3.5:1 in both modes without contrast adjustment.
        new("High-Contrast & Inclusive", nameof(Strings.PaletteHighContrast),
            ["#05C49A", "#5C7CFF", "#FC581E", "#A67FE0", "#87CEFA", "#ECB925"],
            ["#008A6A", "#0000CD", "#EF4B0E", "#663791", "#1280C3", "#744E00"], "#FF83CA", "#A33878"),
        // Hand-tuned modes preserve the designed color on the matching plots.
        new("Sophisticated Pastel", nameof(Strings.PalettePastel),
            ["#D5E8A3", "#C5CBEF", "#DFA895", "#C99AA4", "#B4E3D3", "#CDBA96"],
            ["#6E8C3F", "#6673C2", "#BF6F55", "#A86478", "#3E8F7A", "#957A4E"], "#91A0FF", "#664EB8"),
        new("Vibrant Monochromatic Shift", nameof(Strings.PaletteMonochromatic),
            ["#2E9E5E", "#3A9AE0", "#4F8F84", "#4A7FE8", "#8AD6CF", "#B8C9A8"],
            ["#014421", "#0072B5", "#2F5F57", "#0047AB", "#1F8F87", "#6B8752"], "#FF83CA", "#A33878"),
        // The dark CPU green stays clear of Evergreen's accent greens.
        new("Warm Earth Tones", nameof(Strings.PaletteEarth),
            ["#60CA81", "#E29F3D", "#D7673B", "#B7A8E2", "#E7CCA3", "#CAAF60"],
            ["#428156", "#A06D20", "#963712", "#573669", "#6F4E33", "#706F33"], "#7EA9FF", "#3956B8"),
        new("Cool Tech", nameof(Strings.PaletteTech),
            ["#00A8E8", "#00C9A7", "#FF6F59", "#4B6584", "#80ED99", "#845EC2"],
            null, "#FFC266", "#895B09"),
        new("Studio", nameof(Strings.PaletteStudio),
            ["#59A14F", "#4E79A7", "#F28E2B", "#B07AA1", "#76B7B2", "#EDC949"],
            null, "#D28DFF", "#7439B3"),
        new("Signal", nameof(Strings.PaletteSignal),
            ["#009E73", "#0072B2", "#D55E00", "#CC79A7", "#56B4E9", "#E69F00"],
            ["#007A57", "#0B4F8A", "#A33C00", "#B0588A", "#298DCD", "#B57A00"], "#FF83CA", "#9A387E"),
        new("Botanical", nameof(Strings.PaletteBotanical),
            ["#66A61E", "#7570B3", "#D95F02", "#E7298A", "#1B9E77", "#E6AB02"],
            null, "#CC9CFF", "#7439B3"),
        new("Spectrum", nameof(Strings.PaletteSpectrum),
            ["#22A884", "#3A8FA8", "#7AD151", "#6F75C8", "#B06CD8", "#FDE725"],
            ["#1E8F70", "#2A6F8E", "#4F8F1F", "#3E4A8F", "#5A0F6E", "#8A7A00"], "#F9A17C", "#B4365A"),
        new("Neon", nameof(Strings.PaletteNeonVivid),
            ["#00E5FF", "#FF1493", "#B6FF00", "#FF6D00", "#A100FF", "#FFE600"],
            ["#0090C1", "#F0127F", "#4E9700", "#E55900", "#9A00F0", "#B07D00"], "#FF86A5", "#AD3C61",
            nameof(Strings.PaletteNeonVividDescription)),
        new("Arcade", nameof(Strings.PaletteArcade),
            ["#FF1744", "#2979FF", "#00E676", "#FFEA00", "#D500F9", "#FF9100"],
            ["#F0153F", "#2266F0", "#009C4E", "#B07D00", "#B800D9", "#C24E00"], "#6DD0FF", "#2562B7",
            nameof(Strings.PaletteArcadeDescription)),
        new("Tropical", nameof(Strings.PaletteTropical),
            ["#FF3D71", "#00B8D9", "#FFAB00", "#6554FF", "#00C896", "#FF5630"],
            null, "#A6ADFF", "#6941C6", nameof(Strings.PaletteTropicalDescription)),
        new("Candy", nameof(Strings.PaletteCandy),
            ["#7EE36E", "#5FA8FF", "#FF9C52", "#FF7DB8", "#45E0C6", "#FFD25E"],
            ["#1F6A2D", "#1265C0", "#C2430A", "#910B43", "#0E7A6C", "#694100"], "#A18CFF", "#7439B3",
            nameof(Strings.PaletteCandyDescription)),
        new("Wildberry", nameof(Strings.PaletteWildberry),
            ["#9BD87B", "#81A8FF", "#FD9E5A", "#FF5BA0", "#AA7BD6", "#FFD56C"],
            ["#4D8A2E", "#185BCF", "#B4510C", "#C2195B", "#7436A8", "#724700"], "#6DD0FF", "#17668D",
            nameof(Strings.PaletteWildberryDescription)),
        // Copper's dark set clears 4.75:1 on its brown panel and avoids its peach and gold chrome.
        new("Copper", nameof(Strings.PaletteCopper),
            ["#77DC95", "#AFC0E5", "#F3D447", "#FD9CB6", "#97F4F0", "#C9A9FF"],
            ["#206B31", "#2F60C6", "#8A6A00", "#B52162", "#1A7B87", "#602994"], "#FF9478", "#B4365A",
            nameof(Strings.PaletteCopperDescription)),
        new("Gunmetal", nameof(Strings.PaletteGunmetal),
            ["#5CE47F", "#6BB7FA", "#FFAF21", "#F05FCE", "#9A86FD", "#FF6B4A"],
            ["#297F3B", "#2B60B7", "#B66400", "#B0257F", "#443BBA", "#B32F21"], "#6DD0FF", "#17668D",
            nameof(Strings.PaletteGunmetalDescription))
    ];

    private static readonly Dictionary<string, PaletteDefinition> ByName =
        Definitions.ToDictionary(palette => palette.Name, StringComparer.OrdinalIgnoreCase);

    private static readonly PaletteDefinition Neon = ByName["Neon"];

    internal static IReadOnlyList<string> Names { get; } =
        Array.AsReadOnly(Definitions.Select(palette => palette.Name).ToArray());

    // Keep the disks together in Settings while preserving the chart resource indices.
    internal static T[] InDisplayOrder<T>(IReadOnlyList<T> colors)
    {
        return [colors[0], colors[1], colors[2], colors[5], colors[3], colors[4], colors[6]];
    }

    internal static string DisplayName(string name)
    {
        return name == Custom ? Strings.PaletteCustom : Strings.Get(FindPalette(name).DisplayKey);
    }

    internal static string Description(string name)
    {
        if (name == Custom) return Strings.PaletteCustom;
        var palette = FindPalette(name);
        return Strings.Get(palette.DescriptionKey ?? palette.DisplayKey);
    }

    /// <summary>The palette paired with an appearance; Settings follows it until the user picks another palette.</summary>
    internal static string ForTheme(string? theme)
    {
        if (theme is null) return "Classic";
        // Dispatch unique lengths directly; only the shared lengths need comparisons against multiple names.
        return theme.Length switch
        {
            5 => PaletteForFiveLetterThemeName(theme),
            6 => theme == "Copper" ? theme : "Classic",
            7 => theme == "Crystal" ? "Cool Tech" : "Classic",
            8 => theme == "Gunmetal" ? theme : "Classic",
            19 => theme == "EvergreenInstrument" ? "Warm Earth Tones" : "Classic",
            >= 9 => PaletteForLongThemeName(theme),
            _ => "Classic"
        };
    }

    private static string PaletteForFiveLetterThemeName(string theme)
    {
        return theme switch
        {
            "Candy" => theme,
            "Prism" => "Arcade",
            "Slate" => "Ocean",
            _ => "Classic"
        };
    }

    private static string PaletteForLongThemeName(string theme)
    {
        return theme switch
        {
            "Wildberry" => theme,
            "Porcelain" => "Warm Earth Tones",
            "FrostedPorcelain" => "High-Contrast & Inclusive",
            "MidnightInk" => "Neon",
            "SmokedSapphire" => "Tropical",
            _ => "Classic"
        };
    }

    internal static string Normalize(string? value)
    {
        return FindPalette(value).Name;
    }

    private static PaletteDefinition FindPalette(string? value)
    {
        var name = value?.Trim();
        // Cyberpunk / Neon used the same six hue families as Neon, so saved settings load as Neon.
        if (string.Equals(name, "Cyberpunk / Neon", StringComparison.OrdinalIgnoreCase)) return Neon;
        return name is not null && ByName.TryGetValue(name, out var palette) ? palette : Definitions[0];
    }

    internal static string NormalizeSelection(string? name, CustomChartPalette? custom)
    {
        return custom is not null && string.Equals(name?.Trim(), Custom, StringComparison.OrdinalIgnoreCase)
            ? Custom
            : Normalize(name);
    }

    internal static CustomChartPalette Copy(string? name, bool light)
    {
        return CustomChartPalette.FromColors([.. Colors(name, light), BaseTemperatureColor(name, light)]);
    }

    internal static string[] Colors(string? name, bool light, CustomChartPalette? custom = null)
    {
        if (name == Custom && custom is not null) return custom.ResourceColors();
        var palette = FindPalette(name);
        return (string[])(light ? palette.Light ?? palette.Dark : palette.Dark).Clone();
    }

    // The same accent is used for a fine chart trace and small text inside a gauge.
    // Leave recognizable palette colors alone when they already clear both surfaces.
    internal static string[] ColorsForTheme(string? name, bool light, ThemeFinishes.Finish? finish,
        CustomChartPalette? custom = null)
    {
        var surface = (Color)ColorConverter.ConvertFromString(finish?.Surface ?? (light ? "#F0F5FA" : "#15191E"));
        var plot = (Color)ColorConverter.ConvertFromString(finish?.Plot ?? (light ? "#FFFFFF" : "#15191E"));
        return Colors(name, light, custom).Select(hex => EnsureContrast(
            (Color)ColorConverter.ConvertFromString(hex), surface, plot, light, 4.75, 3.5)).ToArray();
    }

    // Chart strokes only need to clear the plot. Gauge readouts keep the stronger text threshold.
    internal static string[] ChartColorsForTheme(string? name, bool light, ThemeFinishes.Finish? finish,
        CustomChartPalette? custom = null)
    {
        var plot = (Color)ColorConverter.ConvertFromString(finish?.Plot ?? (light ? "#FFFFFF" : "#15191E"));
        return Colors(name, light, custom).Select(hex => EnsureContrast(
            (Color)ColorConverter.ConvertFromString(hex), plot, plot, light, 3.5, 3.5)).ToArray();
    }

    internal static string TemperatureOverlayColor(string? name, bool light, ThemeFinishes.Finish? finish,
        CustomChartPalette? custom = null)
    {
        var hex = name == Custom && custom is not null ? custom.Temperature : BaseTemperatureColor(name, light);
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var plot = (Color)ColorConverter.ConvertFromString(finish?.Plot ?? (light ? "#FFFFFF" : "#15191E"));
        // The overlay also supplies the small legend text.
        return EnsureContrast(color, plot, plot, light, 4.75, 3.5);
    }

    internal static string InterfaceAccent(string? name, bool light, ThemeFinishes.Finish? finish, string cpuColor)
    {
        return finish?.UiAccent ??
               (light ? "#1469B5" : name == Custom ? ColorsForTheme("Classic", false, null)[0] : cpuColor);
    }

    private static string BaseTemperatureColor(string? name, bool light)
    {
        var palette = FindPalette(name);
        return light ? palette.LightTemperature : palette.DarkTemperature;
    }

    internal static double ContrastRatio(Color first, Color second)
    {
        static double Luminance(Color color)
        {
            static double Channel(byte value)
            {
                var normalized = value / 255d;
                return normalized <= 0.04045 ? normalized / 12.92 : Math.Pow((normalized + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        }

        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static string EnsureContrast(Color color, Color surface, Color plot, bool light,
        double readoutMinimum, double traceMinimum)
    {
        bool Passes(Color candidate)
        {
            return ContrastRatio(candidate, surface) >= readoutMinimum &&
                   ContrastRatio(candidate, plot) >= traceMinimum;
        }

        if (Passes(color)) return $"#{color.R:X2}{color.G:X2}{color.B:X2}";

        // Move along the original hue and saturation, changing lightness only.
        var r = color.R / 255d;
        var g = color.G / 255d;
        var b = color.B / 255d;
        var maximum = Math.Max(r, Math.Max(g, b));
        var minimum = Math.Min(r, Math.Min(g, b));
        var delta = maximum - minimum;
        var originalLightness = (maximum + minimum) / 2;
        var saturation = delta == 0 ? 0 : delta / (1 - Math.Abs(2 * originalLightness - 1));
        var hue = delta == 0 ? 0
            : maximum == r ? ((g - b) / delta + 6) % 6
            : maximum == g ? (b - r) / delta + 2 : (r - g) / delta + 4;

        Color At(double value)
        {
            var chroma = (1 - Math.Abs(2 * value - 1)) * saturation;
            // Darkened yellow reads as olive, so turn yellows toward amber as they darken; limes stay green.
            var shifted = light && hue is > 0.65 and < 1.1
                ? hue - (hue - 0.65) * Math.Min(1, (originalLightness - value) / 0.25)
                : hue;
            var x = chroma * (1 - Math.Abs(shifted % 2 - 1));
            var offset = value - chroma / 2;
            var (red, green, blue) = shifted switch
            {
                < 1 => (chroma, x, 0d),
                < 2 => (x, chroma, 0d),
                < 3 => (0d, chroma, x),
                < 4 => (0d, x, chroma),
                < 5 => (x, 0d, chroma),
                _ => (chroma, 0d, x)
            };
            return Color.FromRgb((byte)Math.Round((red + offset) * 255),
                (byte)Math.Round((green + offset) * 255), (byte)Math.Round((blue + offset) * 255));
        }

        var low = light ? 0d : originalLightness;
        var high = light ? originalLightness : 1d;
        for (var i = 0; i < 20; i++)
        {
            var middle = (low + high) / 2;
            if (Passes(At(middle)) == light) low = middle;
            else high = middle;
        }

        var adjusted = At(light ? low : high);
        return $"#{adjusted.R:X2}{adjusted.G:X2}{adjusted.B:X2}";
    }
}