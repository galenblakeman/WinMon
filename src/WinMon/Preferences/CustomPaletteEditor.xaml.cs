using System.ComponentModel;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace WinMon.Preferences;

public sealed partial class CustomPaletteEditor : UserControl
{
    private readonly ColorRow[] _rows;
    private readonly ColorRow[] _displayRows;
    private (CustomChartPalette Palette, string[] Text)? _beforeCopy;

    public CustomPaletteEditor()
    {
        InitializeComponent();
        string[] labels =
        [
            Strings.CPU, Strings.Memory, Strings.Format(Strings.PaletteDiskNumber, 1),
            Strings.Network, Strings.GPU, Strings.Format(Strings.PaletteDiskNumber, 2), Strings.DetailTemperature
        ];
        _rows = labels.Select(label => new ColorRow(label, OnColorChanged)).ToArray();
        _displayRows = ChartPalettes.InDisplayOrder(_rows);
        SetPalette(ChartPalettes.Copy("Classic", false));
        Colors.ItemsSource = _displayRows;
    }

    internal event EventHandler? PaletteChanged;

    internal IReadOnlyList<NamedChartPalette> CopySources { get; set; } = [];
    internal Action<ContextMenu>? ShowCopyMenu { get; set; }
    internal Func<Forms.ColorDialog, Forms.IWin32Window, Forms.DialogResult>? ShowColorPicker { get; set; }

    internal bool LightAppearance { get; private set; }

    internal CustomChartPalette Palette => CustomChartPalette.FromColors(_rows.Select(row => row.Value).ToArray());

    internal void SetPalette(CustomChartPalette palette)
    {
        string[] colors = [.. palette.ResourceColors(), palette.Temperature];
        for (var index = 0; index < _rows.Length; index++) _rows[index].Load(colors[index]);
    }

    private void OnColorChanged()
    {
        PaletteChanged?.Invoke(this, EventArgs.Empty);
    }

    internal int ValidateColors()
    {
        var firstInvalid = -1;
        for (var index = 0; index < _displayRows.Length; index++)
            if (!_displayRows[index].Commit() && firstInvalid == -1)
                firstInvalid = index;
        return firstInvalid;
    }

    internal void FocusField(int index)
    {
        if (ColorField(index) is not { } field) return;
        field.BringIntoView();
        field.Focus();
        field.SelectAll();
    }

    internal TextBox? ColorField(int index)
    {
        UpdateLayout();
        return Colors.ItemContainerGenerator.ContainerFromIndex(index) is ContentPresenter container
            ? container.ContentTemplate.FindName("HexField", container) as TextBox
            : null;
    }

    internal void ShowEffectiveColors(bool light, ThemeFinishes.Finish? finish, bool highContrast)
    {
        LightAppearance = light;
        HighContrastNote.Visibility = highContrast ? Visibility.Visible : Visibility.Collapsed;
        var palette = Palette;
        var strokes = ChartPalettes.ChartColorsForTheme(ChartPalettes.Custom, light, finish, palette);
        var readouts = ChartPalettes.ColorsForTheme(ChartPalettes.Custom, light, finish, palette);
        for (var index = 0; index < strokes.Length; index++)
        {
            var row = _rows[index];
            row.Effective = highContrast || (row.Value == strokes[index] && row.Value == readouts[index])
                ? ""
                : strokes[index] == readouts[index]
                    ? Strings.Format(Strings.PaletteEffectiveColor, strokes[index])
                    : Strings.Format(Strings.PaletteEffectiveChartReadout, strokes[index], readouts[index]);
        }

        var temperature = ChartPalettes.TemperatureOverlayColor(ChartPalettes.Custom, light, finish, palette);
        _rows[^1].Effective = highContrast || temperature == palette.Temperature
            ? ""
            : Strings.Format(Strings.PaletteEffectiveColor, temperature);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var menu = CreateCopyMenu();
        if (ShowCopyMenu is { } show) show(menu);
        else menu.IsOpen = true;
    }

    private ContextMenu CreateCopyMenu()
    {
        var menu = new ContextMenu { PlacementTarget = CopyButton, Placement = PlacementMode.Bottom };
        foreach (var name in ChartPalettes.Names.OrderBy(ChartPalettes.DisplayName,
                     StringComparer.CurrentCultureIgnoreCase))
            AddCopyChoice(ChartPalettes.DisplayName(name), ChartPalettes.Copy(name, LightAppearance));

        if (CopySources.Count > 0) menu.Items.Add(new Separator());
        foreach (var source in CopySources.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase))
            AddCopyChoice(source.Name, source.Colors);

        void AddCopyChoice(string name, CustomChartPalette colors)
        {
            var item = new MenuItem { Header = new TextBlock { Text = name } };
            item.Click += (_, _) =>
            {
                _beforeCopy = (Palette, _rows.Select(row => row.Text).ToArray());
                SetPalette(colors);
                OnColorChanged();
                UndoButton.Visibility = Visibility.Visible;
            };
            menu.Items.Add(item);
        }

        return menu;
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_beforeCopy is not { } previous) return;
        SetPalette(previous.Palette);
        for (var index = 0; index < _rows.Length; index++)
        {
            _rows[index].Text = previous.Text[index];
            _rows[index].Commit();
        }

        OnColorChanged();
        _beforeCopy = null;
        UndoButton.Visibility = Visibility.Collapsed;
        CopyButton.Focus();
    }

    private void Hex_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: ColorRow row }) row.Commit();
    }

    private void Swatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ColorRow row } button || Window.GetWindow(this) is not { } window)
            return;
        using var picker = new Forms.ColorDialog
        {
            FullOpen = true,
            Color = ColorTranslator.FromHtml(row.Value)
        };
        var owner = new PickerOwner(new WindowInteropHelper(window).Handle);
        var result = ShowColorPicker is { } show ? show(picker, owner) : picker.ShowDialog(owner);
        if (result == Forms.DialogResult.OK)
            row.Text = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
        button.Focus();
    }

    private sealed record PickerOwner(IntPtr Handle) : Forms.IWin32Window;

    private sealed class ColorRow(string label, Action colorChanged) : INotifyPropertyChanged
    {
        private string _text = "";
        private string _effective = "";
        private string _error = "";

        public string Label { get; } = label;
        public string PickerLabel => Strings.Format(Strings.PaletteChooseColor, Label);
        public string Value { get; private set; } = "";

        public string Text
        {
            get => _text;
            set
            {
                if (!Set(ref _text, value) || !CustomChartPalette.IsHexColor(value)) return;
                Error = "";
                var normalized = value.ToUpperInvariant();
                if (Value == normalized) return;
                Value = normalized;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
                colorChanged();
            }
        }

        public string Effective
        {
            get => _effective;
            set => Set(ref _effective, value);
        }

        public string Error
        {
            get => _error;
            private set => Set(ref _error, value);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Load(string value)
        {
            Value = value;
            Set(ref _text, value, nameof(Text));
            Error = "";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        }

        internal bool Commit()
        {
            if (!CustomChartPalette.IsHexColor(Text))
            {
                Error = Strings.PaletteHexError;
                return false;
            }

            Text = Value;
            return true;
        }

        private bool Set(ref string field, string value, [CallerMemberName] string? property = null)
        {
            if (field == value) return false;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
            return true;
        }
    }
}