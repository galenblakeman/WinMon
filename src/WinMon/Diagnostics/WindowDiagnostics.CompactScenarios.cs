using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    private async Task VerifyCompactWindowRoundTripAsync(string output, CancellationToken cancellationToken)
    {
        var fullSize = new Size(window.Width, window.Height);
        await CheckWindowPositionRecoveryAsync(output, cancellationToken);
        window.CompactMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await CaptureAsync(Path.Combine(output, "strip-live.png"), 1, cancellationToken);
        VerifyLiveCompactWindow();
        var savedSize = window.SavedFullViewSize(new Rect(window.Left, window.Top, window.Width, window.Height));
        await window.Store.SaveAsync(window.Preferences with { Width = savedSize.Width, Height = savedSize.Height },
            cancellationToken);
        var saved = await window.Store.LoadAsync(cancellationToken);
        // Sizes round-trip unchanged, so exact comparison is intended.
        // ReSharper disable CompareOfFloatsByEqualityOperator
        if (!saved.CompactMode || saved.Width != fullSize.Width || saved.Height != fullSize.Height)
            throw new InvalidOperationException("Compact preferences overwrote full-view dimensions.");
        // ReSharper restore CompareOfFloatsByEqualityOperator
        window.CompactViewButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        VerifyRestoredFullView(fullSize);
    }

    private void VerifyLiveCompactWindow()
    {
        if (!window.CompactMode || window.FullView.Visibility != Visibility.Collapsed ||
            window.CompactStrip.Visibility != Visibility.Visible ||
            window.MainMenu.Visibility != Visibility.Collapsed ||
            window.PinButton.Visibility != Visibility.Visible ||
            Math.Abs(window.Height - MainWindow.CompactHeight) > 0.001 ||
            window.CompactTiles[0].Readout.ValueLabel.Text != window.CpuMetric.ValueLabel.Text)
            throw new InvalidOperationException("Compact mode did not display the native live readings.");
    }

    private void VerifyRestoredFullView(Size fullSize)
    {
        // Sizes round-trip unchanged, so exact comparison is intended.
        // ReSharper disable CompareOfFloatsByEqualityOperator
        if (window.CompactMode || window.Width != fullSize.Width || window.Height != fullSize.Height ||
            window.FullView.Visibility != Visibility.Visible ||
            window.MainMenu.Visibility != Visibility.Visible ||
            window.PinButton.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Full-view restoration failed.");
        // ReSharper restore CompareOfFloatsByEqualityOperator
    }

    private static MainWindow CreateCompactScenarioFixture()
    {
        var fixture = new MainWindow(true)
        {
            Left = 40, Top = 40, Width = 1000, Height = 840,
            Preferences = new MonitorPreferences { PrimaryDrive = "C:", SecondaryDrive = "D:" }
        };
        var now = DateTimeOffset.Now;
        for (var i = 0; i < 120; i++)
        {
            var pulse = Math.Exp(-Math.Pow((i - 94) / 3d, 2));
            var wobble = 2 * Math.Sin(i * 1.7);
            fixture.Session.History.Add(new MonitorSample(now.AddSeconds(i - 119), 32.8 + 45 * pulse + wobble, [], 0,
                i == 45, Stopwatch.Frequency * (i + 1))
            {
                Resources = new ResourceSample
                {
                    TotalMemoryBytes = 32UL * 1_073_741_824, UsedMemoryBytes = 23_056_165_683,
                    CachedBytes = 5UL * 1_073_741_824, PagingReadsPerSecond = 18.5,
                    StandbyBytes = 3UL * 1_073_741_824, ModifiedBytes = 768UL * 1_048_576,
                    FreeBytes = 512UL * 1_048_576, CompressionStoreBytes = 1_024UL * 1_048_576,
                    DiskName = "C:", DiskActivePercent = 6.4 + 62 * pulse + wobble,
                    DiskBytesPerSecond = Math.Abs(i - 94) <= 5 ? 200_000 : 900_000,
                    SecondaryDiskName = "D:", SecondaryDiskActivePercent = 3.5 + 44 * pulse + wobble,
                    GpuPercent = 10.5 + 60 * pulse + wobble,
                    GpuMemoryUsedBytes = Math.Abs(i - 94) <= 5 ? null : 4UL * 1_073_741_824,
                    NetworkId = "fixture", NetworkName = "Ethernet", LinkBitsPerSecond = 1_000_000_000,
                    ReceiveBytesPerSecond = 955_000 + 8_000_000 * pulse, SendBytesPerSecond = 150_000
                }
            });
        }

        return fixture;
    }

    private static void InitializeCompactScenarioReadouts(MainWindow fixture)
    {
        fixture.GpuMetric.Toggle.IsChecked = false;
        if (fixture.Preferences.ShowGpu)
            throw new InvalidOperationException("The Full-view GPU chart toggle did not update its setting.");
        fixture.SetCompactView(true);
        fixture.RefreshVisiblePresentation();
        if (fixture.CompactTiles[5].Box.Visibility != Visibility.Visible)
            throw new InvalidOperationException("A hidden chart series also hid its compact resource gauge.");
        var networkValue = new TextRange(
            fixture.CompactTiles[4].Readout.ValueLabel.ContentStart,
            fixture.CompactTiles[4].Readout.ValueLabel.ContentEnd).Text;
        var fullNetworkValue = new TextRange(fixture.NetworkMetric.ValueLabel.ContentStart,
            fixture.NetworkMetric.ValueLabel.ContentEnd).Text;
        if (networkValue == Strings.MissingReading || networkValue != fullNetworkValue)
            throw new InvalidOperationException($"The compact gauges lost the formatted network rate: {networkValue}.");
    }

    private static async Task CaptureCompactGaugeStylesAsync(MainWindow fixture, FrameworkElement visual, string output,
        CancellationToken cancellationToken)
    {
        foreach (var theme in new[] { "Dark", "Light" })
        {
            fixture.Preferences = fixture.Preferences with { Theme = theme };
            fixture.ApplyTheme();
            foreach (var style in Enum.GetValues<GaugeStyle>())
            foreach (var width in new[] { 1000d, 836d })
            {
                fixture.Preferences = fixture.Preferences with { GaugeStyle = style };
                fixture.ApplyGaugeStyle();
                DrawCompactScenario(fixture, visual, width);
                if (fixture.CompactTiles.Where(tile => tile.Box.Visibility == Visibility.Visible).Any(tile =>
                        tile.Readout.Label != tile.Source.Label ||
                        tile.Readout.DetailLabel.Text != tile.Source.DetailLabel.Text ||
                        new TextRange(tile.Readout.ValueLabel.ContentStart,
                            tile.Readout.ValueLabel.ContentEnd).Text !=
                        new TextRange(tile.Source.ValueLabel.ContentStart,
                            tile.Source.ValueLabel.ContentEnd).Text))
                    throw new InvalidOperationException("Compact readouts did not mirror the Full-view readings.");
                if (fixture.CompactTiles.Any(tile => tile.Readout.GaugeStyle != style ||
                                                     tile.Readout.Toggle.Parent is not null ||
                                                     tile.Readout.Gauge.Visibility != (style == GaugeStyle.None
                                                         ? Visibility.Hidden
                                                         : Visibility.Visible)))
                    throw new InvalidOperationException($"Compact readouts did not follow {style}.");
                foreach (var scale in new[] { 1d, 1.5, 2d })
                    await CaptureVisualAsync(visual,
                        Path.Combine(output,
                            $"gauges-{style.ToString().ToLowerInvariant()}-{theme.ToLowerInvariant()}-{width}-{scale * 100:0}.png"),
                        scale,
                        cancellationToken);
            }
        }
    }

    private static async Task CaptureCompactThemeFinishesAsync(MainWindow fixture, FrameworkElement visual,
        string output, CancellationToken cancellationToken)
    {
        foreach (var theme in ThemeFinishes.Names)
        {
            fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
            fixture.ApplyTheme();
            DrawCompactScenario(fixture, visual, 836);
            await CaptureVisualAsync(visual, Path.Combine(output, $"theme-{theme.ToLowerInvariant()}.png"),
                1, cancellationToken);
        }
    }

    private static async Task CaptureCompactNativePeaksAsync(MainWindow fixture, FrameworkElement visual, string output,
        CancellationToken cancellationToken)
    {
        foreach (var theme in new[] { "Dark", "Light" })
        foreach (var width in new[] { 1000d, 836d })
        {
            fixture.Preferences = fixture.Preferences with
            {
                Theme = theme, GaugeStyle = GaugeStyle.Bowl
            };
            fixture.ApplyTheme();
            DrawCompactScenario(fixture, visual, width);
            VerifyCompactPeakReadouts(fixture);
            await CaptureVisualAsync(visual,
                Path.Combine(output, $"gauges-native-{theme.ToLowerInvariant()}-{width}.png"), 1, cancellationToken);
            if (width == 836)
                await CaptureCompactMemoryDetailsAsync(fixture, output, theme.ToLowerInvariant(), false,
                    cancellationToken);
        }
    }

    private static void VerifyCompactPeakReadouts(MainWindow fixture)
    {
        var memory = fixture.CompactTiles.Single(tile => tile.Source == fixture.MemoryMetric).Readout;
        var disk = fixture.CompactTiles.Single(tile => tile.Source == fixture.DiskMetric).Readout;
        var gpu = fixture.CompactTiles.Single(tile => tile.Source == fixture.GpuMetric).Readout;
        var secondary = fixture.CompactTiles.Single(tile => tile.Source == fixture.SecondaryDiskMetric).Readout;
        var network = fixture.CompactTiles.Single(tile => tile.Source == fixture.NetworkMetric).Readout;
        var expectedDisk = TableMetricText.IoRate(200_000);
        if (memory.ScaleLabel.Text != TableMetricText.Memory(23_056_165_683) ||
            disk.ScaleLabel.Text != expectedDisk ||
            !gpu.ScaleLabel.Text.Contains('%') ||
            !secondary.ScaleLabel.Text.Contains('%') ||
            network.ScaleLabel.Text != RateText.Short(71_640_000) ||
            !memory.PeakIconVisible || !disk.PeakIconVisible || !gpu.PeakIconVisible || !network.PeakIconVisible ||
            !ReferenceEquals(memory.ScaleLabel.ToolTip, fixture.MemoryMetric.ToolTip))
            throw new InvalidOperationException("Compact native peak label did not share Full-view details.");
    }

    private static async Task CaptureCompactUnavailableReadingsAsync(MainWindow fixture, FrameworkElement visual,
        string output, CancellationToken cancellationToken)
    {
        fixture.Preferences = fixture.Preferences with
        {
            SecondaryDrive = null
        };
        DrawCompactScenario(fixture, visual, 836);
        if (fixture.CompactTiles[3].Box.Visibility != Visibility.Collapsed ||
            fixture.CompactStrip.ColumnDefinitions[3].Width.Value != 0)
            throw new InvalidOperationException("Unconfigured second disk left an empty strip column.");
        fixture.ShownSamplingError = SamplingError.ReadingsUnavailable;
        DrawCompactScenario(fixture, visual, 836);
        if (fixture.CompactTiles.Any(t =>
                t.Box.Visibility == Visibility.Visible && t.Readout.ValueLabel.Text != Strings.MissingReading))
            throw new InvalidOperationException("Unavailable readings were presented as live values.");
        await CaptureVisualAsync(visual, Path.Combine(output, "strip-unavailable.png"), 1, cancellationToken);
        await CaptureCompactMemoryDetailsAsync(fixture, output, "unavailable-light", true, cancellationToken);
    }

    private static async Task CaptureCompactTemperatureStatesAsync(MainWindow fixture, FrameworkElement visual,
        string output,
        CancellationToken cancellationToken)
    {
        var history = fixture.Session.History;
        var originalSamples = history.Samples.ToArray();
        var originalCapacity = history.Capacity;
        var originalPreferences = fixture.Preferences;
        try
        {
            var previous = fixture.Session.History.Samples[^1];

            MonitorSample Add(int second, double? limit, GpuThermalReading? thermal, bool staleCpu = false)
            {
                var sample = new MonitorSample(previous.Timestamp.AddSeconds(second), 40, [], 0,
                    MonotonicTimestamp: previous.MonotonicTimestamp + Stopwatch.Frequency * second)
                {
                    Resources = previous.Resources with
                    {
                        CpuPerformanceLimitPercent = limit, CpuPerformanceLimitFlags = limit is null ? null : 2,
                        CpuClockMhz = 4300, CpuTemperature = thermal is null ? null : CpuTemperatureFixture(staleCpu),
                        GpuId = thermal?.AdapterId ?? "", GpuThermals = thermal is null ? [] : [thermal]
                    }
                };
                fixture.Session.History.Add(sample);
                return sample;
            }

            var normal = new GpuThermalReading("fixture/0", "Fixture GPU", 61, 900, 42, 83, 88);
            Add(1, 100, normal);
            foreach (var theme in new[] { "Dark", "Light" })
            {
                fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
                fixture.ApplyTheme();
                DrawCompactScenario(fixture, visual, 836);
                await CaptureVisualAsync(visual,
                    Path.Combine(output, $"temperature-compact-normal-{theme.ToLowerInvariant()}.png"), 1,
                    cancellationToken);
            }

            Add(2, 62, normal with { TemperatureCelsius = 83 });
            Add(3, 62, normal with { TemperatureCelsius = 83 });
            foreach (var theme in new[] { "Dark", "Light" })
            {
                fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
                fixture.ApplyTheme();
                DrawCompactScenario(fixture, visual, 836);
                await CaptureVisualAsync(visual,
                    Path.Combine(output, $"temperature-compact-limited-{theme.ToLowerInvariant()}.png"), 1,
                    cancellationToken);
            }

            Add(4, 100, normal, true);
            foreach (var theme in new[] { "Dark", "Light" })
            {
                fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
                fixture.ApplyTheme();
                DrawCompactScenario(fixture, visual, 836);
                await CaptureVisualAsync(visual,
                    Path.Combine(output, $"temperature-compact-cpu-stale-{theme.ToLowerInvariant()}.png"), 1,
                    cancellationToken);
            }

            Add(5, null, null);
            fixture.HeldCpuTemperatureForFixture = CpuTemperatureFixture(false);
            DrawCompactScenario(fixture, visual, 836);
            await CaptureVisualAsync(visual, Path.Combine(output, "temperature-compact-cpu-held.png"), 1,
                cancellationToken);
            fixture.HeldCpuTemperatureForFixture = default;
            foreach (var theme in new[] { "Dark", "Light" })
            {
                fixture.Preferences = fixture.Preferences with { Theme = theme, GaugeStyle = GaugeStyle.Bowl };
                fixture.ApplyTheme();
                DrawCompactScenario(fixture, visual, 836);
                await CaptureVisualAsync(visual,
                    Path.Combine(output, $"temperature-compact-no-sensor-{theme.ToLowerInvariant()}.png"), 1,
                    cancellationToken);
            }
        }
        finally
        {
            fixture.HeldCpuTemperatureForFixture = default;
            RestoreTemperatureFixture(history, originalSamples, originalCapacity);
            fixture.Preferences = originalPreferences;
            fixture.ApplyTheme();
        }
    }

    private static void RestoreTemperatureFixture(MonitorHistory history, MonitorSample[] samples, int capacity)
    {
        history.Resize(1);
        history.Add(samples[0]);
        history.Resize(capacity);
        foreach (var sample in samples.Skip(1)) history.Add(sample);
    }

    private static void VerifyCompactFullViewRestoration(MainWindow fixture)
    {
        fixture.SetCompactView(false);
        if (Math.Abs(fixture.Height - 840) > 0.001 || Math.Abs(fixture.Width - 1000) > 0.001 ||
            fixture.GpuMetric.Toggle.IsChecked != false)
            throw new InvalidOperationException("Fixture full-view dimensions were not restored.");
    }

    private static void DrawCompactScenario(MainWindow fixture, FrameworkElement visual, double width)
    {
        fixture.RefreshVisiblePresentation();
        visual.Measure(new Size(width, MainWindow.CompactHeight));
        visual.Arrange(new Rect(0, 0, width, MainWindow.CompactHeight));
        visual.UpdateLayout();
    }

    private static async Task CaptureCompactMemoryDetailsAsync(MainWindow fixture, string output, string name,
        bool unavailable, CancellationToken cancellationToken)
    {
        fixture.OpenDetails(fixture.MemoryMetric);
        try
        {
            var details = (MetricDetails)fixture.MemoryMetric.ToolTip;
            var labels = new[]
            {
                Strings.DetailPagingReads, Strings.DetailStandby, Strings.DetailModified,
                Strings.DetailFree, Strings.DetailCompressionStore
            };
            if (details.Rows.Count != 11 ||
                !details.Rows.Skip(4).Take(5).Select(row => row.Label).SequenceEqual(labels) ||
                details.Rows.Skip(4).Take(5).Any(row => row.Value == Strings.MissingReading != unavailable))
                throw new InvalidOperationException(
                    "Memory pressure details lost their labels, values or unavailable state.");
            var surface = new Border
            {
                Padding = new Thickness(12), Resources = fixture.Resources,
                Background = (Brush)fixture.FindResource("Surface"),
                Child = new ContentPresenter { Content = details }
            };
            TextElement.SetForeground(surface, (Brush)fixture.FindResource("Text"));
            surface.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            surface.Arrange(new Rect(surface.DesiredSize));
            await CaptureVisualAsync(surface, Path.Combine(output, $"memory-pressure-{name}.png"), 1,
                cancellationToken);
        }
        finally
        {
            fixture.CloseDetails(fixture.MemoryMetric);
        }
    }
}
