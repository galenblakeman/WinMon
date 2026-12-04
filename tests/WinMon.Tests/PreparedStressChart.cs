using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinMon.Preferences;
using WinMon.Stress;

namespace WinMon.Tests;

public sealed class PreparedStressChart
{
    private static readonly string[] Cases = ["small", "empty", "gaps", "cpu", "gpu", "both"];
    private readonly StressChart _chart = new();
    private readonly int _width;
    private readonly int _height;
    private RenderTargetBitmap? _bitmap;

    public PreparedStressChart(string mode)
    {
        _width = mode == "small" ? 55 : 320;
        _height = mode == "small" ? 32 : mode == "gaps" ? 86 : 168;
        _chart.Resources["Line"] = Brushes.Gray;
        _chart.Resources["PlotSurface"] = Brushes.Black;
        _chart.Resources["CpuChartAccent"] = Brushes.Red;
        _chart.Resources["GpuChartAccent"] = Brushes.DodgerBlue;
        _chart.Resources["Muted"] = Brushes.White;
        _chart.Seconds = 10;

        switch (mode)
        {
            case "small":
            case "empty":
                break;
            case "gaps":
                _chart.UseSeriesPatterns = true;
                _chart.Points =
                [
                    new(0, 0, 20, null, null, null), new(1, 100, 40, null, null, null),
                    new(2, double.NaN, null, null, null, null), new(3, 50, 80, null, null, null),
                    new(9, 75, 90, null, null, null)
                ];
                break;
            case "cpu":
            case "gpu":
            case "both":
                var cpu = mode is "cpu" or "both";
                var gpu = mode is "gpu" or "both";
                _chart.TemperatureUnit = gpu ? TemperatureUnit.Fahrenheit : TemperatureUnit.Celsius;
                _chart.CpuLimit = cpu ? 95 : null;
                _chart.GpuLimit = gpu ? 85 : null;
                _chart.Points = Enumerable.Range(0, 10).Select(second => new StressPoint(second, 30 + second,
                    80 - second,
                    null, cpu ? 70 + second : double.NaN, gpu ? 60 + second : null)).ToArray();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    public void Run()
    {
        _chart.InvalidateVisual();
        _chart.Measure(new Size(_width, _height));
        _chart.Arrange(new Rect(0, 0, _width, _height));
        _chart.UpdateLayout();
        _bitmap = new RenderTargetBitmap(_width, _height, 96, 96, PixelFormats.Pbgra32);
        _bitmap.Render(_chart);
    }

    public string Fingerprint()
    {
        var pixels = new byte[_width * _height * 4];
        (_bitmap ?? throw new InvalidOperationException("Render the chart first.")).CopyPixels(pixels, _width * 4, 0);
        return Convert.ToHexString(SHA256.HashData(pixels));
    }

    public static string LoadedAppPath()
    {
        return typeof(StressChart).Assembly.Location;
    }

    public static string[] Matrix()
    {
        return Cases.Select(mode =>
        {
            var fixture = new PreparedStressChart(mode);
            fixture.Run();
            return fixture.Fingerprint();
        }).ToArray();
    }

    internal IEnumerable<Drawing> Drawings => Leaves(VisualTreeHelper.GetDrawing(_chart));

    private static IEnumerable<Drawing> Leaves(Drawing? drawing)
    {
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
            foreach (var leaf in Leaves(child))
                yield return leaf;
        else if (drawing is not null) yield return drawing;
    }
}