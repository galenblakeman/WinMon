using System.Security;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using WinMon.Preferences;

namespace WinMon.Controls;

/// <summary>Applies the shared WinMon palette for either desktop entry point.</summary>
internal static class ApplicationTheme
{
    internal static (bool Light, ThemeFinishes.Finish? Finish) Resolve(MonitorPreferences preferences)
    {
        var light = preferences.Theme == "Light" || (preferences.Theme == "System" && IsSystemLight());
        var finish = ThemeFinishes.IsFinish(preferences.Theme) ? ThemeFinishes.For(preferences.Theme) : null;
        return (light || finish?.Light == true, finish);
    }

    internal static void Apply(MonitorPreferences preferences)
    {
        var (light, finish) = Resolve(preferences);
        Apply(light, finish, false, null, () => preferences);
    }

    internal static void Apply(bool light, ThemeFinishes.Finish? finish, bool backdropActive, bool? highContrast,
        Func<MonitorPreferences> currentPreferences)
    {
        if (Application.Current is not { } app) return;
        if (highContrast ?? SystemParameters.HighContrast)
        {
            ApplyHighContrastTheme(app);
        }
        else
        {
            ApplyThemeSurfaces(app, light, finish, backdropActive);
            ApplyThemeChrome(app, light, finish, backdropActive);
            ApplyThemeSelection(light, finish);
            ApplyThemeText(currentPreferences, light, finish);
            ApplyThemeAccents(currentPreferences, light, finish);
        }

        foreach (Window window in app.Windows) WindowTheme.Apply(window);
    }

    private static void ApplyHighContrastTheme(Application app)
    {
        app.Resources["Surface"] = SystemColors.WindowBrush;
        app.Resources["PanelSurface"] = SystemColors.WindowBrush;
        app.Resources["Raised"] = SystemColors.ControlBrush;
        app.Resources["TitleBarSurface"] = SystemColors.WindowBrush;
        app.Resources["SectionHeaderSurface"] = SystemColors.WindowBrush;
        app.Resources["PlotSurface"] = SystemColors.WindowBrush;
        app.Resources["SearchSurface"] = SystemColors.WindowBrush;
        app.Resources["SelectedSurface"] = SystemColors.HighlightBrush;
        app.Resources["SelectedText"] = SystemColors.HighlightTextBrush;
        app.Resources["SegmentSelectedSurface"] = SystemColors.HighlightBrush;
        app.Resources["ChipText"] = SystemColors.WindowTextBrush;
        app.Resources["ChipSelectedText"] = SystemColors.HighlightTextBrush;
        app.Resources["SnapshotAccent"] = SystemColors.HighlightBrush;
        app.Resources["ProcessPinAccent"] = SystemColors.WindowTextBrush;
        app.Resources["SnapshotAccentText"] = SystemColors.HighlightTextBrush;
        app.Resources["Text"] = SystemColors.WindowTextBrush;
        app.Resources["TitleText"] = SystemColors.WindowTextBrush;
        app.Resources["TitleMuted"] = SystemColors.WindowTextBrush;
        app.Resources["TitleStatus"] = SystemColors.WindowTextBrush;
        app.Resources["Muted"] = SystemColors.WindowTextBrush;
        app.Resources["InactiveTabText"] = SystemColors.WindowTextBrush;
        app.Resources["Line"] = SystemColors.WindowTextBrush;
        // Resource colors are all WindowText here, so a gauge's empty part needs a different system color.
        app.Resources["GaugeTrack"] = SystemColors.GrayTextBrush;
        app.Resources["Accent"] = SystemColors.HighlightBrush;
        app.Resources["AccentTint"] = SystemColors.WindowBrush;
        app.Resources["AccentButtonText"] = SystemColors.HighlightTextBrush;
        foreach (var key in new[]
                 {
                     "CpuAccent", "MemoryAccent", "DiskAccent", "NetworkAccent", "GpuAccent", "SecondaryDiskAccent",
                     "CpuChartAccent", "MemoryChartAccent", "DiskChartAccent", "NetworkChartAccent",
                     "GpuChartAccent", "SecondaryDiskChartAccent", "TemperatureOverlayAccent"
                 }) app.Resources[key] = SystemColors.WindowTextBrush;
    }

    private static void ApplyThemeSurfaces(Application app, bool light, ThemeFinishes.Finish? finish,
        bool backdropActive)
    {
        SetBrush("Surface", finish?.Surface ?? (light ? "#F0F5FA" : "#15191E"));
        if (finish is null || !finish.Brushed)
            SetBrush("PanelSurface", finish?.Surface ?? (light ? "#F0F5FA" : "#15191E"),
                backdropActive ? finish?.PanelOpacity ?? byte.MaxValue : byte.MaxValue);
        else
            app.Resources["PanelSurface"] = ThemeFinishes.PanelBrush(finish);
        SetBrush("Raised", finish?.Raised ?? (light ? "#FFFFFF" : "#20262D"));
    }

    private static void ApplyThemeChrome(Application app, bool light, ThemeFinishes.Finish? finish, bool backdropActive)
    {
        if (finish is null || !finish.Brushed)
        {
            SetBrush("TitleBarSurface", finish?.Chrome ?? (light ? "#DCE7F1" : "#30343B"),
                backdropActive ? finish?.ChromeOpacity ?? byte.MaxValue : byte.MaxValue);
            if (finish is { GlassSheen: true })
                app.Resources["SectionHeaderSurface"] = ThemeFinishes.GlassHeaderBrush(finish,
                    backdropActive ? finish.HeaderOpacity : byte.MaxValue);
            else
                SetBrush("SectionHeaderSurface", finish?.Header ?? (light ? "#E5EEF7" : "#252A31"),
                    backdropActive ? finish?.HeaderOpacity ?? byte.MaxValue : byte.MaxValue);
        }
        else
        {
            app.Resources["TitleBarSurface"] = ThemeFinishes.ChromeBrush(finish, false);
            app.Resources["SectionHeaderSurface"] = ThemeFinishes.ChromeBrush(finish, true);
        }
    }

    /// <summary>Panel and section header brushes that let a background picture show faintly through them.</summary>
    internal static (Brush Panel, Brush Header) PictureSurfaces(bool light, ThemeFinishes.Finish? finish,
        double chartOpacity)
    {
        var panel = ColorOf(finish?.Surface ?? (light ? "#F0F5FA" : "#15191E"));
        var muted = ColorOf(finish?.Muted ?? (light ? "#465D78" : "#B3BDC8"));
        // Headers sit on the panel, so half their color keeps the picture continuous beneath them.
        return (BackgroundPicture.Tint(panel, BackgroundPicture.PanelOpacity(chartOpacity, light, panel, muted)),
            BackgroundPicture.Tint(ColorOf(finish?.Header ?? (light ? "#E5EEF7" : "#252A31")), 0.5));

        static Color ColorOf(string color) => (Color)ColorConverter.ConvertFromString(color);
    }

    private static void ApplyThemeSelection(bool light, ThemeFinishes.Finish? finish)
    {
        var (surface, selected, selectedText, segment, chipText) = light
            ? ("#FFFFFF", "#1469B5", "#FFFFFF", "#1469B5", "#20334A")
            : ("#15191E", "#20262D", "#EDF2F6", "#3D4855", "#EDF2F6");
        SetBrush("PlotSurface", finish?.Plot ?? surface);
        SetBrush("SearchSurface", finish?.Search ?? surface);
        SetBrush("SelectedSurface", finish?.Selected ?? selected);
        SetBrush("SelectedText", finish?.SelectedText ?? selectedText);
        SetBrush("SegmentSelectedSurface", finish?.SegmentSelected ?? segment);
        SetBrush("ChipText", finish?.Text ?? chipText);
        SetBrush("ChipSelectedText", finish is null
            ? selectedText
            : ThemeFinishes.SelectedChipText(finish));
        SetBrush("SnapshotAccentText", "#07171B");
    }

    private static void ApplyThemeText(Func<MonitorPreferences> currentPreferences, bool light,
        ThemeFinishes.Finish? finish)
    {
        var (defaultText, defaultMuted, track) = light
            ? ("#20334A", "#465D78", "#CCD9E5")
            : ("#EDF2F6", "#B3BDC8", "#35404B");
        var text = finish?.Text ?? defaultText;
        var muted = finish?.Muted ?? defaultMuted;
        SetBrush("Text", text);
        SetBrush("TitleText", finish?.TitleText ?? text);
        SetBrush("TitleMuted", finish?.TitleText ?? muted);
        SetBrush("Muted", muted);
        SetBrush("InactiveTabText", finish is null
            ? muted
            : ThemeFinishes.InactiveTabText(currentPreferences().Theme, finish));
        SetBrush("Line", finish?.Line ?? track);
        SetBrush("GaugeTrack", finish?.GaugeTrack ?? track);
    }

    private static void ApplyThemeAccents(Func<MonitorPreferences> currentPreferences, bool light,
        ThemeFinishes.Finish? finish)
    {
        var (palette, custom) = NamedChartPalette.ForRendering(currentPreferences());
        var colors = ChartPalettes.ColorsForTheme(palette, light, finish, custom);
        var chartColors = ChartPalettes.ChartColorsForTheme(palette, light, finish, custom);
        var keys = new[]
            { "CpuAccent", "MemoryAccent", "DiskAccent", "NetworkAccent", "GpuAccent", "SecondaryDiskAccent" };
        for (var i = 0; i < keys.Length; i++)
        {
            SetBrush(keys[i], colors[i]);
            SetBrush(keys[i].Replace("Accent", "ChartAccent", StringComparison.Ordinal), chartColors[i]);
        }

        SetBrush("TemperatureOverlayAccent", ChartPalettes.TemperatureOverlayColor(palette, light, finish, custom));

        var uiAccent = ChartPalettes.InterfaceAccent(palette, light, finish, colors[0]);
        SetBrush("Accent", uiAccent);
        SetBrush("AccentTint", uiAccent, 0x20);
        SetBrush("AccentButtonText", ChartPalettes.ContrastRatio(
            (Color)ColorConverter.ConvertFromString(uiAccent), Colors.Black) >= 4.5
            ? "#000000"
            : "#FFFFFF");
        SetBrush("SnapshotAccent", uiAccent);
        SetBrush("ProcessPinAccent", uiAccent);
        SetBrush("TitleStatus", finish?.TitleText ?? uiAccent);
    }

    internal static bool IsSystemLight()
    {
        try
        {
            using var key =
                Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch (SecurityException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void SetBrush(string key, string color, byte opacity = byte.MaxValue)
    {
        if (Application.Current is { } app)
        {
            var value = (Color)ColorConverter.ConvertFromString(color);
            app.Resources[key] = new SolidColorBrush(Color.FromArgb(opacity, value.R, value.G, value.B));
        }
    }
}
