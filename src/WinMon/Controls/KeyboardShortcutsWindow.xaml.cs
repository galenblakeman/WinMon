using System.Windows;
using WinMon.Shortcuts;

namespace WinMon.Controls;

internal sealed partial class KeyboardShortcutsWindow : Window
{
    internal KeyboardShortcutsWindow(HotkeyGesture? showGesture, bool shortcutUnavailable)
    {
        InitializeComponent();
        WindowTheme.Attach(this);

        var showKeys = showGesture?.DisplayText ?? Strings.SettingsOff;
        if (showGesture is not null && shortcutUnavailable)
            showKeys = Strings.Format(Strings.ShortcutUnavailableBinding, showKeys);

        var ctrlTab = $"{Strings.Ctrl} + Tab";
        var ctrlShiftTab = $"{Strings.Ctrl} + {Strings.Shift} + Tab";
        var ctrlArrows = Strings.Format(Strings.ShortcutControlArrows, Strings.Ctrl);
        var openIncident = new ShortcutRow(Strings.FlightRecorderOpen, $"{Strings.Ctrl} + O");
        ShortcutGroups.ItemsSource = new ShortcutGroup[]
        {
            new(Strings.ShortcutGlobalGroup, [new(Strings.ShowHideWinMon, showKeys)]),
            new(Strings.ShortcutMainWindowGroup,
            [
                new(Strings.GuideTitle, "F1"),
                new(Strings.FlightRecorderTitle, "F7"),
                openIncident,
                new(Strings.MenuExportCsv, $"{Strings.Ctrl} + E"),
                new(Strings.MenuSettings, $"{Strings.Ctrl} + P"),
                new(Strings.MenuHardwareInfo, $"{Strings.Ctrl} + {Strings.Shift} + I"),
                new(Strings.ShortcutPauseResume, "F8"),
                new(Strings.ShortcutFocusSearch, $"{Strings.Ctrl} + F"),
                new(Strings.ShortcutClearSearch, "Esc"),
                new(Strings.ShortcutNextActivityTab, ctrlTab),
                new(Strings.ShortcutPreviousActivityTab, ctrlShiftTab),
                new(Strings.ShortcutReturnToLive, "Esc")
            ]),
            new(Strings.FlightRecorderTitle,
            [
                openIncident,
                new(Strings.FlightRecorderSave, $"{Strings.Ctrl} + S"),
                new(Strings.ShortcutStepEvents, ctrlArrows)
            ]),
            new(Strings.ShortcutMainChartGroup,
            [
                new(Strings.ShortcutStepSamples, Strings.ShortcutHorizontalArrows),
                new(Strings.ShortcutFirstSample, "Home"),
                new(Strings.ReturnToLive, "End"),
                new(Strings.ShortcutStepMarkers, ctrlArrows)
            ]),
            new(Strings.WinMonSettings,
            [
                new(Strings.ShortcutNextSettingsSection, ctrlTab),
                new(Strings.ShortcutPreviousSettingsSection, ctrlShiftTab)
            ])
        };
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private sealed record ShortcutGroup(string Title, ShortcutRow[] Rows);

    private sealed record ShortcutRow(string Action, string Keys);
}