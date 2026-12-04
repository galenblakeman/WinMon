using System.ComponentModel;

namespace WinMon.Preferences;

/// <summary>A named palette whose preview follows the theme selected in Settings.</summary>
internal sealed class PaletteChoice(string name, NamedChartPalette? custom = null) : INotifyPropertyChanged
{
    public string Name { get; } = name;
    public string DisplayName => custom?.Name ?? ChartPalettes.DisplayName(Name);
    public string Description => custom?.Name ?? ChartPalettes.Description(Name);
    public string Group => custom is null ? Strings.PaletteBuiltIn : Strings.PaletteCustomTab;

    public IReadOnlyList<string> Colors { get; private set; } =
        Swatches(custom is null ? name : ChartPalettes.Custom, false, null, custom?.Colors);

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void UpdateTheme(bool light, ThemeFinishes.Finish? finish = null)
    {
        Colors = Swatches(custom is null ? Name : ChartPalettes.Custom, light, finish, custom?.Colors);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Colors)));
    }

    private static string[] Swatches(string name, bool light, ThemeFinishes.Finish? finish, CustomChartPalette? custom)
    {
        return ChartPalettes.InDisplayOrder<string>(
        [
            .. ChartPalettes.ChartColorsForTheme(name, light, finish, custom),
            ChartPalettes.TemperatureOverlayColor(name, light, finish, custom)
        ]);
    }

    public override string ToString()
    {
        return DisplayName;
    }
}