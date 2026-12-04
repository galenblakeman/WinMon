using System.Windows;
using WinMon.Controls;

namespace WinMon.Preferences;

internal sealed partial class ChartPaletteDialog : Window
{
    private readonly Guid _id;
    private readonly HashSet<string> _otherNames;

    internal ChartPaletteDialog(string title, Guid id, string name, CustomChartPalette colors,
        IReadOnlyList<NamedChartPalette> palettes, bool light, ThemeFinishes.Finish? finish)
    {
        _id = id;
        _otherNames = palettes.Where(entry => entry.Id != id).Select(entry => entry.Name)
            .ToHashSet(NamedChartPalette.NameComparer);
        InitializeComponent();
        WindowTheme.Attach(this);
        Title = title;
        MaxHeight = Math.Max(240, SystemParameters.WorkArea.Height - 32);
        MaxWidth = SystemParameters.WorkArea.Width;
        NameField.Text = name;
        NameField.TextChanged += (_, _) => NameError.Visibility = Visibility.Collapsed;
        Editor.CopySources = palettes.Where(entry => entry.Id != id).ToArray();
        Editor.SetPalette(colors);
        Editor.PaletteChanged += (_, _) => UpdateEffectiveColors();
        UpdateEffectiveColors();
        Loaded += (_, _) =>
        {
            NameField.Focus();
            NameField.SelectAll();
        };

        void UpdateEffectiveColors()
        {
            Editor.ShowEffectiveColors(light, finish, SystemParameters.HighContrast);
        }
    }

    internal NamedChartPalette? Result { get; private set; }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        if (TryAccept()) DialogResult = true;
    }

    internal bool TryAccept()
    {
        var name = NamedChartPalette.NormalizeName(NameField.Text);
        if (name is null || _otherNames.Contains(name))
        {
            NameError.Text = name is null ? Strings.PaletteNameInvalid : Strings.PaletteNameDuplicate;
            NameError.Visibility = Visibility.Visible;
            NameField.BringIntoView();
            NameField.Focus();
            return false;
        }

        var invalid = Editor.ValidateColors();
        if (invalid >= 0)
        {
            Editor.FocusField(invalid);
            return false;
        }

        Result = new NamedChartPalette(_id, name, Editor.Palette);
        return true;
    }
}