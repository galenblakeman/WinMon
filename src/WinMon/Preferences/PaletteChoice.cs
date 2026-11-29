using System.ComponentModel;

namespace WinMon.Preferences;

/// <summary>A named palette whose preview follows the theme selected in Settings.</summary>
internal sealed class PaletteChoice(string name) : INotifyPropertyChanged
{
    public string Name { get; } = name;

    public string DisplayName => ChartPalettes.DisplayName(Name);

    public string Description => ChartPalettes.Description(Name);

    public IReadOnlyList<string> Colors { get; private set; } = Swatches(name, false, null, null);

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void UpdateTheme(bool light, ThemeFinishes.Finish? finish = null, CustomChartPalette? custom = null)
    {
        Colors = Swatches(Name, light, finish, custom);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Colors)));
    }

    private static string[] Swatches(string name, bool light, ThemeFinishes.Finish? finish, CustomChartPalette? custom) =>
        ChartPalettes.InDisplayOrder<string>(
            [.. ChartPalettes.ChartColorsForTheme(name, light, finish, custom),
                ChartPalettes.TemperatureOverlayColor(name, light, finish, custom)]);

    public override string ToString()
    {
        return DisplayName;
    }
}
