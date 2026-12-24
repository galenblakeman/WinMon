using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;

namespace WinMon.Preferences;

/// <summary>A static sample of the selected theme, palette and gauge style, isolated from the saved app resources.</summary>
public sealed partial class AppearancePreview : UserControl
{
    internal MetricReadout GaugePreview => MemoryReadout;

    internal IReadOnlyList<MetricReadout> MetricPreviews =>
        [CpuReadout, MemoryReadout, DiskReadout, NetworkReadout, GpuReadout, SecondaryDiskReadout];

    internal CpuGraph ChartPreview => Chart;

    private readonly MonitorSample[] _samples = Samples();

    internal AppearancePreview()
    {
        InitializeComponent();
        Configure(CpuReadout, Strings.CPU, "CpuAccent", 32.8, "4.30 GHz");
        Configure(MemoryReadout, Strings.Memory, "MemoryAccent", 51.6,
            Strings.Format(Strings.GiB, 32.2, 62.5));
        Configure(DiskReadout, Strings.Format(Strings.DiskLabel, "C:"), "DiskAccent", 42.0,
            Strings.Format(Strings.MBS, 0.2));
        Configure(NetworkReadout, Strings.Network, "NetworkAccent", 28.0, "↑ " + RateText.Format(9_600_000));
        Configure(GpuReadout, Strings.GPU, "GpuAccent", 9.0, "3D");
        Configure(SecondaryDiskReadout, Strings.Format(Strings.DiskLabel, "D:"), "SecondaryDiskAccent", 24.0,
            Strings.Format(Strings.MBS, 0.1));
        Chart.ShowGrid = true;
        Chart.MetricLabels =
        [
            Strings.CPU, Strings.Memory, Strings.Format(Strings.DiskLabel, "C:"),
            Strings.Network, Strings.GPU, Strings.Format(Strings.DiskLabel, "D:")
        ];
        Chart.SetData(_samples, 120, null);
    }

    internal void Update(string theme, string palette, GaugeStyle style, CustomChartPalette? custom = null,
        bool cpuFocus = false, TemperatureUnit unit = TemperatureUnit.Celsius, bool showChart = true,
        bool showGauges = true, BitmapSource? picture = null, double pictureOpacity = 0)
    {
        var finish = ThemeFinishes.IsFinish(theme) ? ThemeFinishes.For(theme) : null;
        var light = theme == "Light" || (theme == "System" && MainWindow.IsSystemLight()) ||
                    finish?.Light == true;
        var highContrast = SystemParameters.HighContrast;
        if (highContrast)
            ApplyHighContrastTheme();
        else
            ApplyNormalTheme(finish, light, palette, custom);

        if (cpuFocus)
            Resources["TemperatureOverlayAccent"] = highContrast
                ? SystemColors.WindowTextBrush
                : Brush(ChartPalettes.TemperatureOverlayColor(palette, light, finish, custom));
        else
            Resources.Remove("TemperatureOverlayAccent");

        UpdatePicture(highContrast ? null : picture, pictureOpacity, light, finish);
        UpdateGauges(style);
        UpdateChart(palette, cpuFocus, unit, showChart, showGauges);
    }

    private void UpdatePicture(BitmapSource? picture, double opacity, bool light, ThemeFinishes.Finish? finish)
    {
        PictureLayer.Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible;
        PictureLayer.Background = picture is null ? null : BackgroundPicture.Fill(picture);
        Chart.Picture = picture is null ? null : new PlotPicture(picture, opacity, PictureLayer);
        if (picture is not null)
            Resources["PanelSurface"] = ApplicationTheme.PictureSurfaces(light, finish, opacity).Panel;
    }

    private void UpdateGauges(GaugeStyle style)
    {
        foreach (var (readout, value) in new[]
                 {
                     (CpuReadout, 32.8), (MemoryReadout, 51.6), (DiskReadout, 42.0),
                     (NetworkReadout, 28.0), (GpuReadout, 9.0), (SecondaryDiskReadout, 24.0)
                 })
        {
            readout.GaugeStyle = style;
            readout.ShowGauge(value, 68, 100, history: History(value), windowSeconds: 120);
        }

        // A spike to the sample peak, then back to the shown value.
        static GaugePoint[] History(double value)
        {
            return [.. Enumerable.Range(0, 121).Select(i => new GaugePoint(i,
                (value + (68 - value) * Math.Exp(-Math.Pow((i - 87) / 7d, 2))) / 100))];
        }
    }

    private void UpdateChart(string palette, bool cpuFocus, TemperatureUnit unit, bool showChart, bool showGauges)
    {
        Chart.UseSeriesPatterns = palette == "Colorblind";
        Chart.VisibleMetrics = cpuFocus ? 1 : palette == ChartPalettes.Custom ? 63 : 31;
        Chart.UseSparseTimeLabels = cpuFocus;
        GaugeGrid.Visibility = showGauges ? Visibility.Visible : Visibility.Collapsed;
        Chart.Visibility = showChart ? Visibility.Visible : Visibility.Collapsed;
        if (showChart)
            PreviewSurface.SetResourceReference(Border.BackgroundProperty, "PanelSurface");
        else
            PreviewSurface.ClearValue(Border.BackgroundProperty);
        Chart.Margin = new Thickness(0, showGauges ? 6 : 0, 0, 0);
        ChartRow.Height = new GridLength(showChart ? showGauges ? cpuFocus ? 132 : 104 : 300 : 0);
        Chart.TemperatureUnit = unit;
        var chartType = cpuFocus ? ResourceChartType.Focus : ResourceChartType.Overlay;
        if (Chart.ChartType != chartType)
        {
            Chart.ChartType = chartType;
            Chart.SetData(_samples, 120, null);
        }

        Chart.InvalidateVisual();
    }

    private static readonly string[] AccentKeys =
        ["CpuAccent", "MemoryAccent", "DiskAccent", "NetworkAccent", "GpuAccent", "SecondaryDiskAccent"];

    private static SolidColorBrush Brush(string color, byte opacity = byte.MaxValue)
    {
        var value = (Color)ColorConverter.ConvertFromString(color);
        var brush = new SolidColorBrush(Color.FromArgb(opacity, value.R, value.G, value.B));
        brush.Freeze();
        return brush;
    }

    private static void Configure(MetricReadout readout, string label, string accentKey, double value, string detail)
    {
        readout.IsHitTestVisible = false;
        readout.Label = label;
        readout.AccentKey = accentKey;
        readout.Toggle.Focusable = false;
        readout.ValueLabel.Text = Strings.Format(Strings.PercentOneDecimal, value);
        readout.DetailLabel.Text = detail;
    }

    private static MonitorSample[] Samples()
    {
        var now = DateTimeOffset.UtcNow;
        return Enumerable.Range(0, 121).Select(i =>
        {
            var pulse = Math.Exp(-Math.Pow((i - 87) / 7d, 2));
            return new MonitorSample(now.AddSeconds(i - 120), 32.8 + 40 * pulse, [], 0)
            {
                Resources = new ResourceSample
                {
                    TotalMemoryBytes = 1000, UsedMemoryBytes = (ulong)(516 + 140 * pulse),
                    DiskName = "C:", DiskActivePercent = 15 + 60 * pulse,
                    SecondaryDiskName = "D:", SecondaryDiskActivePercent = 12 + 48 * pulse,
                    NetworkId = "preview", ReceiveBytesPerSecond = 100_000 + 5_000_000 * pulse,
                    SendBytesPerSecond = 80_000,
                    GpuId = "preview", GpuPercent = 9 + 55 * pulse,
                    CpuTemperature = new CpuTemperatureReading(Guid.Empty, "preview", "CPU", "preview", "CPU",
                        47 + 23 * Math.Exp(-Math.Pow((i - 94) / 13d, 2)), "preview")
                }
            };
        }).ToArray();
    }

    private void ApplyHighContrastTheme()
    {
        Resources["PanelSurface"] = SystemColors.WindowBrush;
        Resources["PlotSurface"] = SystemColors.WindowBrush;
        Resources["Text"] = SystemColors.WindowTextBrush;
        Resources["Muted"] = SystemColors.WindowTextBrush;
        Resources["Line"] = SystemColors.WindowTextBrush;
        Resources["GaugeTrack"] = SystemColors.GrayTextBrush;
        foreach (var key in AccentKeys)
        {
            Resources[key] = SystemColors.WindowTextBrush;
            Resources[key.Replace("Accent", "ChartAccent", StringComparison.Ordinal)] =
                SystemColors.WindowTextBrush;
        }

        Resources["Accent"] = SystemColors.HighlightBrush;
    }

    private void ApplyNormalTheme(ThemeFinishes.Finish? finish, bool light, string palette, CustomChartPalette? custom)
    {
        ApplySurfaceColors(finish, light);
        ApplyPaletteColors(finish, light, palette, custom);
    }

    private void ApplySurfaceColors(ThemeFinishes.Finish? finish, bool light)
    {
        Resources["PanelSurface"] = finish is { Brushed: true }
            ? ThemeFinishes.PanelBrush(finish)
            : Brush(finish?.Surface ?? (light ? "#F0F5FA" : "#15191E"), finish?.PanelOpacity ?? byte.MaxValue);
        Resources["PlotSurface"] = Brush(finish?.Plot ?? (light ? "#FFFFFF" : "#15191E"));
        ApplyTextColors(finish, light);
    }

    private void ApplyTextColors(ThemeFinishes.Finish? finish, bool light)
    {
        Resources["Text"] = Brush(finish?.Text ?? (light ? "#20334A" : "#EDF2F6"));
        Resources["Muted"] = Brush(finish?.Muted ?? (light ? "#465D78" : "#B3BDC8"));
        Resources["Line"] = Brush(finish?.Line ?? (light ? "#CCD9E5" : "#35404B"));
        Resources["GaugeTrack"] = Brush(finish?.GaugeTrack ?? (light ? "#CCD9E5" : "#35404B"));
    }

    private void ApplyPaletteColors(ThemeFinishes.Finish? finish, bool light, string palette,
        CustomChartPalette? custom)
    {
        var colors = ChartPalettes.ColorsForTheme(palette, light, finish, custom);
        var chartColors = ChartPalettes.ChartColorsForTheme(palette, light, finish, custom);
        for (var i = 0; i < AccentKeys.Length; i++)
        {
            Resources[AccentKeys[i]] = Brush(colors[i]);
            Resources[AccentKeys[i].Replace("Accent", "ChartAccent", StringComparison.Ordinal)] =
                Brush(chartColors[i]);
        }

        Resources["Accent"] = Brush(ChartPalettes.InterfaceAccent(palette, light, finish, colors[0]));
    }
}
