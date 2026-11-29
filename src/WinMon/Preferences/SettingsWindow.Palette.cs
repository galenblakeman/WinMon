using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace WinMon.Preferences;

public sealed partial class SettingsWindow
{
    private readonly CustomPaletteEditor _customPaletteEditor = new();
    private readonly CheckBox _paletteFocusPreview = new()
    {
        Visibility = Visibility.Collapsed,
        Margin = new Thickness(0, 6, 0, 0)
    };
    private readonly ObservableCollection<PaletteChoice> _paletteChoices;
    private PaletteChoice? _customPaletteChoice;
    private readonly TabControl _appearanceTabs = new();
    private readonly TabItem _gaugesTab = new();
    private readonly TabItem _customPaletteTab = new();
    private bool _customPaletteDraftInitialized;

    internal CustomPaletteEditor CustomPaletteEditor => _customPaletteEditor;
    internal CheckBox PaletteFocusPreview => _paletteFocusPreview;
    internal TabControl AppearanceTabs => _appearanceTabs;

    internal void ShowCustomPaletteSettings()
    {
        ShowSection(SettingsSection.Appearance);
        _appearanceTabs.SelectedItem = _customPaletteTab;
    }

    private TabControl CreateAppearanceTabs(StackPanel themeAndCharts, StackPanel gauges)
    {
        var resources = new ResourceDictionary
        {
            Source = new Uri("/WinMon;component/Preferences/SettingsTabs.xaml", UriKind.Relative)
        };
        _appearanceTabs.Style = (Style)resources["SettingsTabs"];
        AutomationProperties.SetName(_appearanceTabs, Strings.Appearance);
        var chartsPreview = new PreviewHost { Child = _appearancePreview, Margin = new Thickness(0, 8, 0, 4) };
        var gaugesPreview = new PreviewHost { Margin = chartsPreview.Margin };
        themeAndCharts.Children.Add(_paletteFocusPreview);
        themeAndCharts.Children.Add(chartsPreview);
        ResetChartPreferencesButton.Content = Strings.ResetChartPreferences;
        ResetChartPreferencesButton.HorizontalAlignment = HorizontalAlignment.Right;
        ResetChartPreferencesButton.Margin = new Thickness(0, 6, 0, 0);
        ResetChartPreferencesButton.ToolTip = Strings.ChartPreferencesNote;
        ToolTipService.SetShowOnDisabled(ResetChartPreferencesButton, true);
        AutomationProperties.SetHelpText(ResetChartPreferencesButton, Strings.ChartPreferencesNote);
        ResetChartPreferencesButton.Click += (_, _) =>
        {
            ResetChartPreferencesRequested = true;
            ResetChartPreferencesButton.IsEnabled = false;
        };
        themeAndCharts.Children.Add(ResetChartPreferencesButton);
        gauges.Children.Add(gaugesPreview);
        _gaugesTab.Header = Strings.SettingsGauges;
        _gaugesTab.Content = gauges;
        _customPaletteTab.Header = Strings.PaletteCustomTab;
        _customPaletteTab.Content = _customPaletteEditor;
        _appearanceTabs.Items.Add(new TabItem { Header = Strings.AppearanceThemeAndCharts, Content = themeAndCharts });
        _appearanceTabs.Items.Add(_gaugesTab);
        _appearanceTabs.Items.Add(_customPaletteTab);
        _appearanceTabs.SelectedIndex = 0;
        _appearanceTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, _appearanceTabs)) return;
            if (!ReferenceEquals(_appearanceTabs.SelectedItem, _customPaletteTab))
            {
                var target = ReferenceEquals(_appearanceTabs.SelectedItem, _gaugesTab) ? gaugesPreview : chartsPreview;
                if (target.Child is null)
                {
                    chartsPreview.Child = null;
                    gaugesPreview.Child = null;
                    target.Child = _appearancePreview;
                }
                UpdateAppearancePreview();
            }
            else if (!_customPaletteDraftInitialized)
            {
                var (light, finish) = PaletteAppearance();
                _customPaletteEditor.SetPalette(ChartPalettes.Copy(_paletteSelector.SelectedValue as string, light));
                _customPaletteEditor.ShowEffectiveColors(light, finish, SystemParameters.HighContrast);
                _customPaletteDraftInitialized = true;
            }
            _page.ScrollToTop();
        };
        return _appearanceTabs;
    }

    private void InitializePaletteEditor()
    {
        _paletteFocusPreview.Content = Strings.PalettePreviewCpuFocus;
        _paletteFocusPreview.Checked += (_, _) => UpdateAppearancePreview();
        _paletteFocusPreview.Unchecked += (_, _) => UpdateAppearancePreview();
        _customPaletteEditor.PaletteChanged += (_, _) =>
        {
            var (light, finish) = PaletteAppearance();
            var custom = _customPaletteEditor.Palette;
            if (_customPaletteChoice is null)
            {
                _customPaletteChoice = new PaletteChoice(ChartPalettes.Custom);
                _paletteChoices.Add(_customPaletteChoice);
            }
            _customPaletteChoice.UpdateTheme(light, finish, custom);
            _customPaletteEditor.ShowEffectiveColors(light, finish, SystemParameters.HighContrast);
            UpdateAppearancePreview();
        };
        UpdatePaletteSelection();

        Loaded += (_, _) => SystemEvents.UserPreferenceChanged += PaletteSystemPreferenceChanged;
        Unloaded += (_, _) => SystemEvents.UserPreferenceChanged -= PaletteSystemPreferenceChanged;
    }

    private void PaletteSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            UpdatePalettePreviews();
            UpdateAppearancePreview();
        });
    }

    private (bool Light, ThemeFinishes.Finish? Finish) PaletteAppearance()
    {
        var theme = _themeSelector.SelectedValue as string;
        var finish = ThemeFinishes.IsFinish(theme) ? ThemeFinishes.For(theme!) : null;
        return (theme == "Light" || (theme == "System" && MainWindow.IsSystemLight()) || finish?.Light == true, finish);
    }

    private void UpdatePalettePreviews()
    {
        var (light, finish) = PaletteAppearance();
        var custom = _customPaletteChoice is null ? null : _customPaletteEditor.Palette;
        foreach (var choice in _paletteChoices) choice.UpdateTheme(light, finish, custom);
        if (_customPaletteDraftInitialized)
            _customPaletteEditor.ShowEffectiveColors(light, finish, SystemParameters.HighContrast);
    }

    private void UpdateAppearancePreview()
    {
        var palette = _paletteSelector.SelectedValue as string ?? "Classic";
        var unit = _temperatureUnitSelector.SelectedValue as TemperatureUnit? ?? TemperatureUnit.Celsius;
        var showGauges = ReferenceEquals(_appearanceTabs.SelectedItem, _gaugesTab);
        _appearancePreview.Update(_themeSelector.SelectedValue as string ?? "Dark", palette, SelectedGaugeStyle,
            palette == ChartPalettes.Custom ? _customPaletteEditor.Palette : null,
            !showGauges && palette == ChartPalettes.Custom && _paletteFocusPreview.IsChecked == true, unit,
            showChart: !showGauges, showGauges: showGauges);
    }

    private void UpdatePaletteSelection()
    {
        var customSelected = _paletteSelector.SelectedValue is ChartPalettes.Custom;
        _paletteFocusPreview.Visibility = customSelected ? Visibility.Visible : Visibility.Collapsed;
        UpdateAppearancePreview();
    }
}
