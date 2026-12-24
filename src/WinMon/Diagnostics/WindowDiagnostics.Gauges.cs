using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    /// <summary>Render every gauge style in both themes at the default and minimum widths, with illustrative data.</summary>
    internal static async Task CaptureGaugeDiagnosticsAsync(string output, CancellationToken cancellationToken)
    {
        var fixture = new MainWindow(true)
        {
            Left = 40, Top = 40, Width = 1000, Height = 840,
            Preferences = new MonitorPreferences { PrimaryDrive = "C:", SecondaryDrive = "D:" }
        };
        // Showing the fixture must preserve its synthetic history and in-memory preferences.
        fixture.Loaded -= fixture.OnLoaded;
        var now = DateTimeOffset.Now;
        for (var i = 0; i < 120; i++)
        {
            var pulse = Math.Exp(-Math.Pow((i - 94) / 3d, 2));
            fixture.Session.History.Add(new MonitorSample(now.AddSeconds(i - 119), 32.8 + 45 * pulse, [], 0,
                MonotonicTimestamp: Stopwatch.Frequency * (i + 1))
            {
                Resources = new ResourceSample
                {
                    TotalMemoryBytes = 64UL * 1_073_741_824, UsedMemoryBytes = 35_433_480_192,
                    CommittedBytes = 48UL << 30, CommitLimitBytes = 64UL << 30,
                    CachedBytes = 12UL << 30, PagingReadsPerSecond = 2,
                    DiskName = "C:", DiskActivePercent = 0.1 + 62 * pulse,
                    DiskBytesPerSecond = i == 94 ? 200_000 : 900_000,
                    DiskResponseSeconds = 0.0007, DiskQueueLength = 0.02, DiskFreeBytes = 312UL << 30,
                    SecondaryDiskName = "D:", SecondaryDiskActivePercent = 97 + 2 * pulse,
                    SecondaryDiskBytesPerSecond = 300_000,
                    SecondaryDiskResponseSeconds = 0.0018, SecondaryDiskQueueLength = 0.08,
                    SecondaryDiskFreeBytes = 1300UL << 30,
                    GpuEngine = "3D", GpuPercent = 9 + 60 * pulse, GpuId = "gpu/0", GpuDeviceInstanceId = "gpu/0",
                    GpuMemoryUsedBytes = 4UL * 1_073_741_824, GpuGraphicsClockMhz = 1860,
                    GpuMemoryTotalBytes = 12UL << 30, GpuSharedMemoryUsedBytes = 512UL << 20,
                    GpuThermals = [new("gpu/0", "Fixture GPU", 37, 900, 20, null, null)],
                    CpuClockMhz = 4300, CpuKernelPercent = 2.8, ProcessCount = 231, ThreadCount = 4186,
                    HardwareFans =
                    [
                        new("Fixture CPU fan", 1240, true),
                        new("Shared loop pump", 870, false) { SensorId = "/board/fan/2" },
                        new("Radiator fan", 0, false) { SensorId = "/board/fan/3" }
                    ],
                    NetworkId = "fixture", NetworkName = "Ethernet", LinkBitsPerSecond = 1_000_000_000,
                    ReceiveBytesPerSecond = 1_190 + 8_000_000 * pulse, SendBytesPerSecond = 2_100,
                    ReceivedBytesSinceStart = 183UL << 20
                }
            });
        }

        MetricReadout[] readouts =
        [
            fixture.CpuMetric, fixture.MemoryMetric, fixture.DiskMetric, fixture.SecondaryDiskMetric,
            fixture.NetworkMetric, fixture.GpuMetric
        ];
        var visual = (FrameworkElement)fixture.Content;
        var arcs = new[] { GaugeStyle.Bowl, GaugeStyle.Needle, GaugeStyle.SegmentedArc };
        var heights = new SortedSet<double>();
        await CaptureGaugeStylesAsync();
        await CaptureCustomPaletteSettingsAsync(fixture.Preferences, output, cancellationToken);
        await CaptureExpandedGaugesAsync();
        await CaptureNativePeakLabelsAsync();
        await CaptureAppearanceFinishesAsync();
        await CaptureBackdropsAsync();
        VerifyUnavailableGauges();
        await CaptureSavedSettingsAsync();
        await CaptureTemperatureStatesAsync();
        await CaptureBackgroundPicturesAsync();

        await File.WriteAllTextAsync(Path.Combine(output, "gauges.json"), JsonSerializer.Serialize(new
        {
            Styles = Enum.GetNames<GaugeStyle>(), Themes = new[] { "Dark", "Light" }.Concat(ThemeFinishes.Names),
            Widths = new[] { 1000, 836, (int)MainWindow.DashboardMinimumWidth },
            ReadoutHeight = heights.Single(), NetworkPeakOnArcs = true, CornerLabelsOnArcs = true,
            UnavailableHidesGauges = true, PreferenceRoundTrip = true, SettingsPreview = true,
            NativePeakValuesAndTooltips = true
        }), cancellationToken);
        return;

        async Task CaptureGaugeStylesAsync()
        {
            foreach (var theme in new[] { "Dark", "Light" })
            foreach (var style in Enum.GetValues<GaugeStyle>())
            {
                fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = style };
                fixture.ApplyTheme();
                foreach (var width in new[] { 1000d, 836d, MainWindow.DashboardMinimumWidth })
                {
                    Draw(width);
                    VerifyReadoutWidths(style, width);
                    VerifyGaugeVisibility(style);
                    VerifyGaugeArcGeometry(style, width);
                    if (style == GaugeStyle.Bowl) VerifyBowlAlignment(width);
                    VerifyGaugePeakLabels(style, width);
                    await CaptureVisualAsync(visual,
                        Path.Combine(output,
                            $"gauges-{style.ToString().ToLowerInvariant()}-{theme.ToLowerInvariant()}-{width}.png"),
                        1, cancellationToken);
                }
            }
        }

        void VerifyReadoutWidths(GaugeStyle style, double width)
        {
            foreach (var readout in readouts)
            {
                heights.Add(readout.ActualHeight);
                if (arcs.Contains(style) && width == MainWindow.DashboardMinimumWidth &&
                    !readout.ValueLabel.FontSize.Equals(18d))
                    throw new InvalidOperationException($"{style} did not use the 18-DIP reading for {readout.Label}.");
                var shown = readout.ValueLabel.ActualWidth;
                readout.ValueLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (readout.ValueLabel.DesiredSize.Width > shown + 0.5)
                    throw new InvalidOperationException($"{style} clipped {readout.Label} at {width} DIPs.");
            }

            visual.UpdateLayout();
        }

        void VerifyGaugeVisibility(GaugeStyle style)
        {
            if (readouts.Any(readout => readout.GaugeStyle != style ||
                                        readout.Gauge.Visibility != (style == GaugeStyle.None
                                            ? Visibility.Hidden
                                            : Visibility.Visible)))
                throw new InvalidOperationException($"{style} did not draw on every available reading.");
        }

        void VerifyGaugeArcGeometry(GaugeStyle style, double width)
        {
            // The needle is a full-size half circle; arcs holding the value are at most slightly wider.
            var widening = style == GaugeStyle.Needle ? 1 : MetricGauge.BowlWidening;
            var minRadius = width == MainWindow.DashboardMinimumWidth ? 35 : 38;
            if (arcs.Contains(style) && readouts.Any(readout =>
                    readout.Gauge.ArcBounds() is var (_, radiusX, radiusY) &&
                    (radiusX < radiusY - 0.001 || radiusX > radiusY * widening + 0.001 || radiusY < minRadius)))
                throw new InvalidOperationException(
                    $"{style} is not a full-size, nearly round half circle at {width} DIPs: " + string.Join(", ",
                        readouts.Select(readout => readout.Gauge.ArcBounds()).Select(arc =>
                            $"{arc.RadiusX:0.#}×{arc.RadiusY:0.#}")));
        }

        void VerifyBowlAlignment(double width)
        {
            foreach (var readout in readouts)
            {
                var strip = (Grid)readout.Parent;
                var column = Grid.GetColumn(readout);
                var columnCenter = strip.ColumnDefinitions.Take(column).Sum(part => part.ActualWidth) +
                                   strip.ColumnDefinitions[column].ActualWidth / 2;
                var gaugeCenter = readout.Gauge.TranslatePoint(readout.Gauge.ArcBounds().Center, strip).X;
                var valueCenter = readout.ValueLabel.TranslatePoint(
                    new Point(readout.ValueLabel.ActualWidth / 2, 0), strip).X;
                if (Math.Abs(gaugeCenter - columnCenter) > 0.5 ||
                    Math.Abs(valueCenter - columnCenter) > 0.5)
                    throw new InvalidOperationException(
                        $"{readout.Label} bowl or value is off-center at {width} DIPs: " +
                        $"column {columnCenter:0.#}, bowl {gaugeCenter:0.#}, value {valueCenter:0.#}.");
            }
        }

        void VerifyGaugePeakLabels(GaugeStyle style, double width)
        {
            var scaled = fixture.NetworkMetric.ScaleLabel;
            var visible = style.HasPeakLabel() && width >= MainWindow.NarrowDashboardWidth;
            if (visible != (scaled.Visibility == Visibility.Visible) ||
                (style.HasPeakLabel() && scaled.Text != RateText.Short(64_009_520)) ||
                (style.HasPeakLabel() && scaled.Text == "100M"))
                throw new InvalidOperationException($"{style} showed the network peak wrongly.");
            (MetricReadout Readout, string Text)[] corners =
            [
                (fixture.CpuMetric, Strings.Format(Strings.GaugePeakShort, 78d)),
                (fixture.MemoryMetric, TableMetricText.Memory(35_433_480_192)),
                (fixture.DiskMetric, TableMetricText.IoRate(200_000)),
                (fixture.SecondaryDiskMetric, TableMetricText.IoRate(300_000)),
                (fixture.GpuMetric, Strings.Format(Strings.GaugePeakShort, 69d))
            ];
            if (corners.Any(corner => InvalidGaugeCorner(style, corner)))
                throw new InvalidOperationException($"{style} showed a resource corner label wrongly.");
            var gpuDetail = fixture.GpuMetric.DetailLabel;
            var expectedGpuDetail = Strings.Format(Strings.GaugeGpuTemperaturePair,
                Strings.Format(Strings.GaugeGpuClockMHz, 1860d),
                Strings.Format(Strings.TemperatureCelsiusValue, 37d));
            if (gpuDetail.Text != expectedGpuDetail)
                throw new InvalidOperationException($"{style} did not show the GPU clock and temperature.");
            if (fixture.NetworkMetric.PeakIconVisible != visible)
                throw new InvalidOperationException($"{style} showed the network peak icon wrongly.");
        }

        async Task CaptureExpandedGaugesAsync()
        {
            var gaugePreferences = fixture.Preferences;
            fixture.Show();
            try
            {
                await CaptureExpandedGaugeDetailsAsync(fixture, visual, output, cancellationToken);
            }
            finally
            {
                fixture.Hide();
                fixture.Preferences = gaugePreferences;
            }
        }

        async Task CaptureNativePeakLabelsAsync()
        {
            // Labels reuse the utilization peak sample; RAM and disk examples have deliberately different
            // native values from their latest samples, so the smoke catches accidental independent native peaks.
            foreach (var theme in new[] { "Dark", "Light" })
            foreach (var width in new[] { 1000d, 836d })
            {
                fixture.Preferences = fixture.Preferences with
                {
                    Theme = theme, GaugeStyle = GaugeStyle.Bowl
                };
                fixture.ApplyTheme();
                Draw(width);
                fixture.OpenDetails(fixture.MemoryMetric);
                var details = (MetricDetails)fixture.MemoryMetric.ToolTip;
                if (!details.Peak.Contains(Strings.GaugePeakRamUsed, StringComparison.Ordinal) ||
                    !details.Peak.Contains(Strings.GaugePeakAtTime[..2], StringComparison.Ordinal) ||
                    !ReferenceEquals(fixture.MemoryMetric.ScaleLabel.ToolTip, details))
                    throw new InvalidOperationException("Native peak labels or tooltip details were unavailable.");
                fixture.CloseDetails(fixture.MemoryMetric);
                fixture.OpenDetails(fixture.NetworkMetric);
                var networkDetails = (MetricDetails)fixture.NetworkMetric.ToolTip;
                // The fixture peaks just over 8 MB/s, so byte-rate rounding gives a 10 MB/s scale.
                var expectedScale = Strings.Format(Strings.NetworkScale0, RateText.Format(80_000_000));
                if (!networkDetails.Peak.Split('\n').Contains(expectedScale, StringComparer.Ordinal))
                    throw new InvalidOperationException(
                        $"Network peak tooltip did not retain its gauge scale '{expectedScale}': {networkDetails.Peak}");
                fixture.CloseDetails(fixture.NetworkMetric);
                var disk = fixture.DiskMetric.ScaleLabel.Text;
                var expectedDisk = TableMetricText.IoRate(200_000);
                var expectedGpu = Strings.Format(Strings.GaugePeakShort, 69d);
                if (disk != expectedDisk || fixture.GpuMetric.ScaleLabel.Text != expectedGpu)
                    throw new InvalidOperationException(
                        "Disk throughput or GPU utilization peak label is incorrect: " +
                        $"disk '{disk}' expected '{expectedDisk}', GPU '{fixture.GpuMetric.ScaleLabel.Text}' expected '{expectedGpu}'.");
                await CaptureVisualAsync(visual,
                    Path.Combine(output, $"gauges-native-{theme.ToLowerInvariant()}-{width}.png"), 1, cancellationToken);
            }
        }

        async Task CaptureAppearanceFinishesAsync()
        {
            // Appearance finishes change brushes only, so one full-size bowl capture per finish is sufficient.
            foreach (var theme in ThemeFinishes.Names)
            {
                fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
                fixture.ApplyTheme();
                Draw(1000, 840);
                if (readouts.Any(readout => Math.Abs(readout.ActualHeight - MetricReadout.LayoutHeight) > 0.001))
                    throw new InvalidOperationException($"{theme} changed the resource strip height.");
                await CaptureVisualAsync(visual, Path.Combine(output, $"theme-{theme.ToLowerInvariant()}.png"),
                    1, cancellationToken);
            }
        }

        async Task CaptureBackdropsAsync()
        {
            // RenderTargetBitmap cannot include the DWM backdrop. Capture the composed window as well.
            fixture.Left = SystemParameters.WorkArea.Left + 20;
            fixture.Top = SystemParameters.WorkArea.Top + 20;
            fixture.Width = 1000;
            fixture.Height = 840;
            fixture.Show();
            var backdropResults = new List<object>();
            try
            {
                foreach (var theme in new[] { "FrostedPorcelain", "SmokedSapphire", "Crystal", "Slate", "Prism" })
                {
                    fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
                    fixture.ApplyTheme();
                    Draw(1000, 840);
                    // The title row may be taller than the native buttons at the current DPI.
                    if (WindowTheme.CaptionButtonBounds(fixture) is { } buttons &&
                        (Math.Abs(fixture.CaptionButtonFiller.ActualWidth - fixture.TitleBarArea.Margin.Right) > 0.5 ||
                         Math.Abs(fixture.CaptionButtonFiller.ActualHeight -
                                  Math.Max(0, fixture.TitleRow.ActualHeight - buttons.Bottom)) > 0.5))
                        throw new InvalidOperationException($"{theme} left a gap below the native caption buttons.");
                    backdropResults.Add(new
                    {
                        Theme = theme, Active = fixture.BackdropActive,
                        PanelOpacity = ((SolidColorBrush)fixture.FindResource("PanelSurface")).Color.A
                    });
                    var path = Path.Combine(output, $"backdrop-{theme.ToLowerInvariant()}.png");
                    try
                    {
                        await CaptureExampleWindowAsync(fixture, path, cancellationToken);
                    }
                    catch (InvalidOperationException ex) when (ex.Message.Contains("must be foreground",
                                                                   StringComparison.Ordinal))
                    {
                        // Keep a content-only capture when Windows denies foreground activation, as Services smoke does.
                        var contentPath = Path.ChangeExtension(path, null) + "-content.png";
                        await CaptureVisualAsync((FrameworkElement)fixture.Content, contentPath, 1, cancellationToken);
                        await File.AppendAllTextAsync(Path.Combine(output, "content-capture-notes.txt"),
                            Path.GetFileName(contentPath) + ": WPF content capture; native caption not verified.\n",
                            cancellationToken);
                    }
                }
            }
            finally
            {
                fixture.Hide();
            }

            await File.WriteAllTextAsync(Path.Combine(output, "backdrops.json"),
                JsonSerializer.Serialize(backdropResults), cancellationToken);
        }

        async Task CaptureBackgroundPicturesAsync()
        {
            // Hard black and white edges are the least readable picture a user could choose.
            var pixels = new byte[640 * 400 * 4];
            for (var y = 0; y < 400; y++)
            for (var x = 0; x < 640; x++)
            {
                var offset = (y * 640 + x) * 4;
                var white = (x / 80 + y / 80) % 2 == 0;
                pixels[offset] = white ? (byte)255 : (byte)(x * 255 / 640);
                pixels[offset + 1] = white ? (byte)255 : (byte)0;
                pixels[offset + 2] = white ? (byte)255 : (byte)(y * 255 / 400);
                pixels[offset + 3] = 255;
            }

            var picture = BitmapSource.Create(640, 400, 96, 96, PixelFormats.Bgra32, null, pixels, 640 * 4);
            picture.Freeze();
            var original = fixture.Preferences;
            // Rows paint their own background, so an empty list would not show whether they hide the picture.
            var last = fixture.Session.History.Samples[^1];
            fixture.Session.History.Add(last with
            {
                Timestamp = last.Timestamp.AddSeconds(1),
                MonotonicTimestamp = last.MonotonicTimestamp + Stopwatch.Frequency,
                Processes = [.. Enumerable.Range(1, 8).Select(i =>
                    new ProcessUsage(i, i, $"fixture-{i}", 9 - i, (ulong)i << 28, i * 1_000))]
            });
            try
            {
                foreach (var theme in new[] { "Dark", "Light", "Copper", "Slate" })
                {
                    fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
                    fixture.ShowBackgroundPictureForFixture(picture);
                    Draw(1000, 840);
                    if (fixture.PictureLayer.Visibility != Visibility.Visible || fixture.BackdropActive)
                        throw new InvalidOperationException($"{theme} did not show the background picture.");
                    if (fixture.Processes.Rows.FirstOrDefault(row => row.IsVisible || row.ActualHeight > 0) is not
                        { Background: SolidColorBrush { Color.A: 0 } })
                        throw new InvalidOperationException($"{theme} process rows hide the background picture.");
                    await CaptureVisualAsync(visual, Path.Combine(output, $"picture-{theme.ToLowerInvariant()}.png"),
                        1, cancellationToken);
                }

                fixture.SetCompactView(true);
                Draw(fixture.Width, fixture.Height);
                await CaptureVisualAsync(visual, Path.Combine(output, "picture-compact.png"), 1, cancellationToken);
                fixture.SetCompactView(false);

                var settings = new SettingsWindow(fixture.Preferences with { Theme = "Dark" }, () => [],
                    captureFolder: Path.Combine(output, "Captures")) { Left = 40, Top = 40 };
                try
                {
                    settings.ShowBackgroundPicture(picture);
                    settings.Show();
                    settings.ShowSection(SettingsSection.Appearance);
                    await CaptureVisualAsync((FrameworkElement)settings.Content,
                        Path.Combine(output, "picture-settings.png"), 1, cancellationToken);
                }
                finally
                {
                    settings.Close();
                }
            }
            finally
            {
                fixture.Preferences = original;
                fixture.ShowBackgroundPictureForFixture(null);
            }
        }

        void VerifyUnavailableGauges()
        {
            if (heights.Count != 1 || Math.Abs(heights.Single() - MetricReadout.LayoutHeight) > 0.001)
                throw new InvalidOperationException($"Readout heights varied by style: {string.Join(", ", heights)}.");

            fixture.ShownSamplingError = SamplingError.ReadingsUnavailable;
            Draw(836);
            if (readouts.Any(readout => readout.Gauge.Visibility == Visibility.Visible ||
                                        readout.ScaleLabel.Visibility == Visibility.Visible))
                throw new InvalidOperationException("Unavailable readings kept their gauges or corner labels.");
            fixture.ShownSamplingError = null;
        }

        async Task CaptureSavedSettingsAsync()
        {
            var store = new PreferenceStore(Path.Combine(output, "gauge-settings.json"));
            await store.SaveAsync(fixture.Preferences with { GaugeStyle = GaugeStyle.SegmentedArc }, cancellationToken);
            if ((await store.LoadAsync(cancellationToken)).GaugeStyle != GaugeStyle.SegmentedArc)
                throw new InvalidOperationException("The gauge style did not survive a save and load.");

            fixture.Preferences = fixture.Preferences with
            {
                Theme = "Dark", GaugeStyle = GaugeStyle.Bowl
            };
            fixture.ApplyTheme();
            var settings = new SettingsWindow(fixture.Preferences, () => [],
                captureFolder: Path.Combine(output, "Captures")) { Left = 40, Top = 40 };
            try
            {
                settings.Show();
                settings.ShowSection(SettingsSection.Appearance);
                if (settings.GaugePreview.GaugeStyle != GaugeStyle.Bowl ||
                    settings.GaugePreview.Gauge.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Settings did not preview the saved gauge style.");
                await CaptureVisualAsync((FrameworkElement)settings.Content, Path.Combine(output, "settings-gauges.png"),
                    1, cancellationToken);
                settings.ThemeSelector.SelectedValue = "Porcelain";
                settings.PaletteSelector.SelectedValue = "Ocean";
                settings.GaugeSelector.SelectedValue = GaugeStyle.Needle;
                await CaptureVisualAsync((FrameworkElement)settings.Content,
                    Path.Combine(output, "settings-appearance-porcelain.png"), 1, cancellationToken);
                settings.AppearanceTabs.SelectedIndex = 1;
                foreach (var style in Enum.GetValues<GaugeStyle>().Where(style => style.IsHistory()))
                {
                    settings.GaugeSelector.SelectedValue = style;
                    await CaptureVisualAsync((FrameworkElement)settings.Content,
                        Path.Combine(output, $"settings-gauges-{style.ToString().ToLowerInvariant()}.png"), 1,
                        cancellationToken);
                }
            }
            finally
            {
                settings.Close();
            }
        }

        async Task CaptureTemperatureStatesAsync()
        {
            // Temperature presentation states: normal paired sensor, both limit markers, then an absent sensor.
            // These stay in the existing gauge mode so dark/light review covers the regular full resource strip.
            var temperatureHistory = fixture.Session.History;
            var originalTemperatureSamples = temperatureHistory.Samples.ToArray();
            var originalTemperatureCapacity = temperatureHistory.Capacity;
            var originalTemperaturePreferences = fixture.Preferences;
            try
            {
                var lastTemperatureSample = fixture.Session.History.Samples[^1];

                MonitorSample AddTemperatureSample(int second, double? limit, GpuThermalReading? thermal,
                    bool staleCpu = false)
                {
                    var sample = new MonitorSample(lastTemperatureSample.Timestamp.AddSeconds(second), 45, [], 0,
                        MonotonicTimestamp: lastTemperatureSample.MonotonicTimestamp + Stopwatch.Frequency * second)
                    {
                        Resources = lastTemperatureSample.Resources with
                        {
                            CpuPerformanceLimitPercent = limit,
                            CpuClockMhz = 4300,
                            CpuTemperature = thermal is null ? null : CpuTemperatureFixture(staleCpu),
                            DiskTemperatureCelsius = thermal is null ? null : 39,
                            SecondaryDiskTemperatureCelsius = thermal is null ? null : 44,
                            CpuPerformanceLimitFlags = limit is null ? null : 2,
                            GpuId = thermal is null ? "" : thermal.AdapterId,
                            GpuThermals = thermal is null ? [] : [thermal]
                        }
                    };
                    fixture.Session.History.Add(sample);
                    return sample;
                }

                var normalThermal = new GpuThermalReading("fixture/0", "Fixture GPU", 61, 900, 42, 83, 88);
                AddTemperatureSample(1, 100, normalThermal);
                foreach (var theme in new[] { "Dark", "Light" })
                {
                    fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
                    fixture.ApplyTheme();
                    Draw(1000);
                    await CaptureVisualAsync(visual,
                        Path.Combine(output, $"temperature-normal-{theme.ToLowerInvariant()}.png"),
                        1, cancellationToken);
                    fixture.CpuPackageWattsForFixture = 42.5;
                    fixture.HardwareSensorsForFixture =
                    [
                        new(HardwareSensorKind.BoardTemperature, null, "VRM MOS", 43, 1),
                        new(HardwareSensorKind.BoardTemperature, null, "Chipset", 41, 1),
                        new(HardwareSensorKind.BoardVoltage, null, "+12 V", 12.032, 1),
                        new(HardwareSensorKind.GpuTemperature, normalThermal.AdapterId, "GPU Hot Spot", 74, 1),
                        new(HardwareSensorKind.GpuTemperature, normalThermal.AdapterId, "GPU Memory Junction", 68, 1),
                        new(HardwareSensorKind.GpuPower, normalThermal.AdapterId, "GPU Package", 123.4, 1),
                        new(HardwareSensorKind.GpuFan, normalThermal.AdapterId, "GPU Fan 1", 900, 1),
                        new(HardwareSensorKind.GpuFan, normalThermal.AdapterId, "GPU Fan 2", 970, 1),
                        new(HardwareSensorKind.NvmeEnduranceUsed, "C:", null, 7, 1),
                        new(HardwareSensorKind.NvmeAvailableSpare, "C:", null, 100, 1)
                    ];
                    try
                    {
                        fixture.Show();
                        foreach (var (metric, name) in new[]
                                 {
                                     (fixture.CpuMetric, "cpu-hardware-sensors"),
                                     (fixture.GpuMetric, "gpu-hardware-sensors"),
                                     (fixture.DiskMetric, "nvme-health")
                                 })
                        {
                            var tooltip = new ToolTip { Content = metric.ToolTip, PlacementTarget = metric };
                            try
                            {
                                fixture.OpenDetails(metric);
                                tooltip.IsOpen = true;
                                await fixture.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render,
                                    cancellationToken);
                                await CaptureVisualAsync(tooltip,
                                    Path.Combine(output, $"{name}-{theme.ToLowerInvariant()}.png"),
                                    1, cancellationToken);
                            }
                            finally
                            {
                                tooltip.IsOpen = false;
                                fixture.CloseDetails(metric);
                            }
                        }
                    }
                    finally
                    {
                        fixture.Hide();
                        fixture.CpuPackageWattsForFixture = null;
                        fixture.HardwareSensorsForFixture = [];
                    }
                }

                AddTemperatureSample(2, 62, normalThermal with { TemperatureCelsius = 83 });
                AddTemperatureSample(3, 62, normalThermal with { TemperatureCelsius = 83 });
                foreach (var theme in new[] { "Dark", "Light" })
                {
                    fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
                    fixture.ApplyTheme();
                    Draw(1000);
                    await CaptureVisualAsync(visual,
                        Path.Combine(output, $"temperature-limited-{theme.ToLowerInvariant()}.png"),
                        1, cancellationToken);
                }

                AddTemperatureSample(4, 100, normalThermal, true);
                foreach (var theme in new[] { "Dark", "Light" })
                {
                    fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
                    fixture.ApplyTheme();
                    Draw(1000);
                    await CaptureVisualAsync(visual,
                        Path.Combine(output, $"temperature-cpu-stale-{theme.ToLowerInvariant()}.png"),
                        1, cancellationToken);
                }

                AddTemperatureSample(5, null, null);
                fixture.HeldCpuTemperatureForFixture = CpuTemperatureFixture(false);
                Draw(1000);
                await CaptureVisualAsync(visual, Path.Combine(output, "temperature-cpu-held.png"), 1, cancellationToken);
                fixture.HeldCpuTemperatureForFixture = default;
                foreach (var theme in new[] { "Dark", "Light" })
                {
                    fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
                    fixture.ApplyTheme();
                    Draw(1000);
                    await CaptureVisualAsync(visual,
                        Path.Combine(output, $"temperature-no-sensor-{theme.ToLowerInvariant()}.png"),
                        1, cancellationToken);
                }
            }
            finally
            {
                fixture.HeldCpuTemperatureForFixture = default;
                RestoreTemperatureFixture(temperatureHistory, originalTemperatureSamples, originalTemperatureCapacity);
                fixture.Preferences = originalTemperaturePreferences;
                fixture.ApplyTheme();
            }
        }

        void Draw(double width, double height = 420)
        {
            fixture.RefreshVisiblePresentation();
            visual.Measure(new Size(width, height));
            visual.Arrange(new Rect(0, 0, width, height));
            visual.UpdateLayout();
            // Gauges draw at their arranged size, so refresh once more as a live tick would.
            fixture.RefreshVisiblePresentation();
            visual.UpdateLayout();
        }
    }

    private static async Task CaptureCustomPaletteSettingsAsync(MonitorPreferences preferences, string output,
        CancellationToken cancellationToken)
    {
        var settings = new SettingsWindow(preferences with
        {
            Theme = "Porcelain", ChartPalette = "Ocean", GaugeStyle = GaugeStyle.Needle
        }, () => [], captureFolder: Path.Combine(output, "Captures")) { Left = 40, Top = 40 };
        try
        {
            settings.Width = settings.MinWidth;
            settings.Show();
            settings.ShowCustomPaletteSettings();
            var midnight = new NamedChartPalette(Guid.NewGuid(), "Midnight",
                ChartPalettes.Copy("Ocean", true) with { Temperature = "#FFFFFF" });
            var file = Path.Combine(output, "fixture" + ChartPaletteFile.Extension);
            ChartPaletteFile.Write(file, [midnight]);
            try
            {
                midnight = ChartPaletteFile.Read(file, [])[0];
            }
            finally
            {
                File.Delete(file);
            }

            settings.ApplyPaletteEdit(midnight);
            settings.ApplyPaletteEdit(new NamedChartPalette(Guid.NewGuid(), "Glacier",
                ChartPalettes.Copy("Ocean", true)));
            await CaptureCustomPaletteEditorAsync(midnight);
            await CaptureFocusPreviewsAsync(midnight);
            await CapturePaletteDropdownAsync();
            await CaptureGaugePreviewAsync();
        }
        finally
        {
            settings.Close();
        }

        async Task CaptureCustomPaletteEditorAsync(NamedChartPalette midnight)
        {
            settings.ScrollSettingsPageToTop();
            settings.PaletteSelector.SelectedValue = midnight.Selection;
            var dialog = settings.CreatePaletteDialog(midnight);
            dialog.Show();
            try
            {
                await CaptureVisualAsync((FrameworkElement)dialog.Content,
                    Path.Combine(output, "settings-custom-palette-dialog.png"), 1, cancellationToken);
            }
            finally
            {
                dialog.Close();
            }

            await CaptureVisualAsync((FrameworkElement)settings.Content,
                Path.Combine(output, "settings-custom-palette-tab.png"), 1, cancellationToken);
        }

        async Task CaptureFocusPreviewsAsync(NamedChartPalette midnight)
        {
            settings.PaletteSelector.SelectedValue = "Ocean";
            settings.AppearanceTabs.SelectedIndex = 0;
            settings.UpdateLayout();
            if (!settings.PaletteFocusPreview.IsVisible || settings.PaletteSelector.SelectedValue is not "Ocean")
                throw new InvalidOperationException("The built-in palette did not show the CPU Focus preview option.");
            settings.PaletteFocusPreview.IsChecked = true;
            if (settings.CombinedPreview.ChartPreview.TemperatureAxis == (0, 150))
                throw new InvalidOperationException("The built-in palette did not show a Focus temperature trace.");
            await CaptureVisualAsync((FrameworkElement)settings.Content,
                Path.Combine(output, "settings-built-in-palette-focus.png"), 1, cancellationToken);

            settings.PaletteSelector.SelectedValue = midnight.Selection;
            if (!Equals(settings.PaletteSelector.SelectedValue, midnight.Selection) ||
                settings.CombinedPreview.GaugeGrid.Visibility != Visibility.Collapsed ||
                settings.CombinedPreview.ChartPreview.TemperatureAxis == (0, 150))
                throw new InvalidOperationException("Settings did not update the Custom palette and Focus preview.");

            await CaptureVisualAsync((FrameworkElement)settings.Content,
                Path.Combine(output, "settings-appearance-theme-and-charts.png"), 1, cancellationToken);
            await CaptureVisualAsync(settings.CombinedPreview,
                Path.Combine(output, "settings-custom-palette-focus.png"),
                1, cancellationToken);
        }

        async Task CapturePaletteDropdownAsync()
        {
            var selector = settings.PaletteSelector;
            selector.IsDropDownOpen = true;
            try
            {
                if (selector.Template.FindName("PART_Popup", selector) is Popup { Child: FrameworkElement dropdown })
                    await CaptureVisualAsync(dropdown, Path.Combine(output, "settings-palette-dropdown.png"),
                        1, cancellationToken);
            }
            finally
            {
                selector.IsDropDownOpen = false;
            }
        }

        async Task CaptureGaugePreviewAsync()
        {
            settings.AppearanceTabs.SelectedIndex = 1;
            if (settings.CombinedPreview.ChartPreview.Visibility != Visibility.Collapsed ||
                settings.CombinedPreview.GaugeGrid.Visibility != Visibility.Visible ||
                settings.GaugePreview.GaugeStyle != GaugeStyle.Needle)
                throw new InvalidOperationException("The Gauges tab did not show the gauge-only preview.");
            await CaptureVisualAsync((FrameworkElement)settings.Content,
                Path.Combine(output, "settings-appearance-gauges.png"), 1, cancellationToken);
        }
    }

    private static async Task CaptureExpandedGaugeDetailsAsync(MainWindow fixture, FrameworkElement visual,
        string output, CancellationToken cancellationToken)
    {
        fixture.Width = 836;
        fixture.Preferences = fixture.Preferences with { Theme = "Dark", GaugeStyle = GaugeStyle.SegmentedArc };
        fixture.ApplyTheme();
        var strip = fixture.FullGaugeDetails;
        var source = PresentationSource.FromVisual(fixture) ??
                     throw new InvalidOperationException("Meter divider has no presentation source.");
        Press(strip, Key.Down);
        fixture.RefreshVisiblePresentation();
        visual.UpdateLayout();
        AssertText(strip.Cpu, column => column.First, Strings.GaugeDetailsProcesses, "231");
        AssertText(strip.Memory, column => column.First, Strings.GaugeDetailsCommit, TableMetricText.Percent(75));
        AssertText(strip.Network, column => column.Third, Strings.DetailAdapter, "Ethernet");
        if (strip.DetailsHeight != GaugeDetailsStrip.ExpandedHeight)
            throw new InvalidOperationException("The divider did not expand the full view.");
        await CaptureVisualAsync(visual, Path.Combine(output, "gauges-details-full-836.png"), 1, cancellationToken);

        await CaptureFanAssignmentsAsync();
        await CaptureCompactDetailsAsync();
        await CaptureFanSettingsAsync();

        async Task CaptureFanAssignmentsAsync()
        {
            if (SensorSetupBroker.Supported)
            {
                fixture.Preferences = fixture.Preferences with { CpuTemperatureMonitoringEnabled = true };
                fixture.CpuPackageWattsForFixture = 74;
                fixture.RefreshVisiblePresentation();
                AssertText(strip.Cpu, column => column.First, Strings.GaugeDetailsFan,
                    Strings.Format(Strings.TemperatureFanRpmValue, 1240d));
                AssertText(strip.Cpu, column => column.Second, Strings.DetailPower, Strings.Format("{0:0} W", 74d));
                AssertText(strip.Cpu, column => column.Third, Strings.GaugeDetailsKernel, TableMetricText.Percent(2.8));
                AssertText(strip.Gpu, column => column.First, Strings.GaugeDetailsFan,
                    Strings.Format(Strings.TemperatureFanRpmValue, 900d));

                var pump = new FanChannelPreference(null, "/board/fan/2", "Shared loop pump");
                var radiator = new FanChannelPreference(null, "/board/fan/3", "Radiator fan");
                SelectFans(pump, radiator);
                AssertFan(strip.Cpu, pump, 870d);
                AssertFan(strip.Gpu, radiator, 0d);
                SelectFans(pump, radiator with { SensorId = "/board/fan/missing" });
                AssertFan(strip.Gpu, radiator, null);
                SelectFans(pump, pump);
                AssertFan(strip.Gpu, pump, 870d);
                await CaptureVisualAsync(visual, Path.Combine(output, "gauges-details-shared-loop-full-836.png"), 1,
                    cancellationToken);
            }
        }

        async Task CaptureCompactDetailsAsync()
        {
            fixture.SetCompactView(true);
            var strip = fixture.CompactGaugeDetails;
            if (fixture.Height != MainWindow.CompactHeight + GaugeDetailsStrip.ExpandedHeight ||
                strip.DetailsHeight != GaugeDetailsStrip.ExpandedHeight)
                throw new InvalidOperationException(
                    $"Compact view did not retain the expanded meter height: window {fixture.Height}, rows {strip.DetailsHeight}.");
            await CaptureVisualAsync(visual, Path.Combine(output, "gauges-details-compact-836.png"), 1, cancellationToken);
            if (fixture.Preferences.CpuFanChannel is { } shared)
            {
                AssertFan(strip.Cpu, shared, 870d);
                AssertFan(strip.Gpu, shared, 870d);
            }

            fixture.Preferences = fixture.Preferences with { SecondaryDrive = null };
            fixture.RefreshVisiblePresentation();
            if (strip.SecondaryDisk.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("The details retained a column for an unconfigured secondary disk.");
            Press(strip, Key.Up);
            if (strip.DetailsHeight != 0 || fixture.FullGaugeDetails.DetailsHeight != 0 ||
                fixture.Height != MainWindow.CompactHeight)
                throw new InvalidOperationException("The divider did not collapse the rows in both views.");
            await CaptureVisualAsync(visual, Path.Combine(output, "gauges-details-collapsed-836.png"), 1,
                cancellationToken);
            fixture.SetCompactView(false);
            fixture.Preferences = fixture.Preferences with
            {
                SecondaryDrive = "D:", CpuTemperatureMonitoringEnabled = false, CpuFanChannel = null,
                GpuFanChannels = new Dictionary<string, FanChannelPreference>()
            };
            fixture.CpuPackageWattsForFixture = null;
        }

        async Task CaptureFanSettingsAsync()
        {
            if (SensorSetupBroker.Supported && fixture.Session.History.Latest?.Resources is { } fanSample)
            {
                var settings = new SettingsWindow(fixture.Preferences with { CpuTemperatureMonitoringEnabled = true },
                    () => [],
                    changeCpuTemperatureMonitoring: (_, _) =>
                        Task.FromResult(new SensorMonitoringChangeResult(true, SensorMonitoringState.Active)),
                    cpuTemperatureMonitoringState: SensorMonitoringState.Active,
                    loadGpuDevices: () => [new("gpu/0", "Fixture GPU", "gpu/0")]) { Owner = fixture };
                try
                {
                    settings.ConfigureFanSelection(fanSample, () => (fanSample.HardwareFans, []));
                    settings.Show();
                    await settings.LoadGpuDevicesAsync();
                    settings.ShowSection(SettingsSection.HardwareSensors);
                    settings.CpuFanSelector.SelectedIndex = settings.GpuFanSelector.SelectedIndex = 1;
                    await CaptureVisualAsync((FrameworkElement)settings.Content, Path.Combine(output, "settings-fans.png"),
                        1, cancellationToken);
                    settings.RefreshCpuTemperatureMonitoringState(SensorMonitoringState.ServiceRestartRequired);
                    await CaptureVisualAsync((FrameworkElement)settings.Content,
                        Path.Combine(output, "settings-sensor-service-restart.png"), 1, cancellationToken);
                }
                finally
                {
                    settings.Close();
                }
            }
        }

        void Press(GaugeDetailsStrip details, Key key)
        {
            details.Divider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
        }

        void SelectFans(FanChannelPreference cpu, FanChannelPreference gpu)
        {
            fixture.Preferences = fixture.Preferences with
            {
                CpuFanChannel = cpu,
                GpuFanChannels = new Dictionary<string, FanChannelPreference> { ["gpu/0"] = gpu }
            };
            fixture.RefreshVisiblePresentation();
        }

        static void AssertFan(ContentControl control, FanChannelPreference channel, double? rpm)
        {
            var value = rpm is { } speed
                ? Strings.Format(Strings.TemperatureFanRpmValue, speed)
                : Strings.MissingReading;
            AssertText(control, column => column.First, Strings.GaugeDetailsFan, value);
            var reading = ((GaugeDetailsStrip.Column)control.Content).First;
            var expected = $"{channel.Name} — {(rpm.HasValue ? value : Strings.Unavailable)}";
            if (reading.LabelHelp != expected || reading.ValueHelp != expected)
                throw new InvalidOperationException($"The gauge details did not identify {channel.Name}.");
        }

        static void AssertText(ContentControl control, Func<GaugeDetailsStrip.Column, GaugeDetailsStrip.Reading> pick,
            string label, string value)
        {
            if (control.Content is not GaugeDetailsStrip.Column column || pick(column) is not { } reading ||
                reading.Label != label || reading.Value != value)
                throw new InvalidOperationException($"The gauge details did not show {label} {value}.");
        }
    }

    private static CpuTemperatureReading? CpuTemperatureFixture(bool stale)
    {
        var now = Stopwatch.GetTimestamp();
        var observed = stale ? now - 6 * Stopwatch.Frequency : now;
        return SensorSnapshotValidation.TryGetReading(new SensorSnapshot(
            Guid.Parse("B44EA93F-5545-4B2B-870F-EA026F7871C9"), 1, observed, Stopwatch.Frequency,
            SensorServiceQuality.Complete, new("cpu/0", "Fixture CPU", "cpu/0/package", "CPU Package", 52,
                "LibreHardwareMonitorLib 0.9.6", observed)), now);
    }

    // Named diagnostic seam: tests must not depend on a compiler-generated lambda ordinal.
    internal static bool InvalidGaugeCorner(GaugeStyle style, (MetricReadout Readout, string Text) corner)
    {
        var labeled = style.HasPeakLabel();
        var visible = labeled && !corner.Readout.HidePeakLabel;
        return corner.Readout.ScaleLabel.Text != (labeled ? corner.Text : "") ||
               (labeled && !ReferenceEquals(corner.Readout.ScaleLabel.ToolTip, corner.Readout.ToolTip)) ||
               corner.Readout.ScaleLabel.Visibility == Visibility.Visible != visible ||
               corner.Readout.PeakIconVisible != visible;
    }
}
