using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinMon.Preferences;

namespace WinMon.Controls;

/// <summary>The picture behind a chart's plot, positioned as part of the picture that fills <paramref name="Host"/>.</summary>
/// <param name="Image">Frozen picture.</param>
/// <param name="Opacity">Picture opacity within the plot, from 0 to 1.</param>
/// <param name="Host">Element the whole picture covers.</param>
internal sealed record PlotPicture(ImageSource Image, double Opacity, FrameworkElement Host);

/// <summary>Reads, stores and blends the optional background picture.</summary>
internal static class BackgroundPicture
{
    internal const int MinimumOpacity = 5;
    internal const int MaximumOpacity = 40;
    internal const int DefaultOpacity = 35;
    private const int MaximumPixels = 2560;
    private const double MinimumTextContrast = 4.5;

    /// <summary>Whether the error means the file is missing, unreadable or not a supported picture.</summary>
    internal static bool IsReadError(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException or NotSupportedException or FormatException
            or ArgumentException or OverflowException or InvalidOperationException or COMException
            or OutOfMemoryException;
    }

    /// <summary>Decode a picture no larger than the stored size, turned the way its camera recorded it.</summary>
    internal static BitmapSource Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.None).Frames[0];
        var rotation = Orientation(frame);
        var longest = Math.Max(frame.PixelWidth, frame.PixelHeight);
        var wide = frame.PixelWidth >= frame.PixelHeight;
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (longest > MaximumPixels && wide) image.DecodePixelWidth = MaximumPixels;
        else if (longest > MaximumPixels) image.DecodePixelHeight = MaximumPixels;
        image.Rotation = rotation;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static Rotation Orientation(BitmapFrame frame)
    {
        try
        {
            return (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") switch
            {
                (ushort)3 => Rotation.Rotate180,
                (ushort)6 => Rotation.Rotate90,
                (ushort)8 => Rotation.Rotate270,
                _ => Rotation.Rotate0
            };
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            return Rotation.Rotate0;
        }
    }

    /// <summary>Save a copy in the settings folder, so moving the original does not lose the picture.</summary>
    /// <returns>The new file's name.</returns>
    internal static string Save(BitmapSource picture, string folder)
    {
        Directory.CreateDirectory(folder);
        var name = $"background-{Guid.NewGuid():N}.jpg";
        var path = Path.Combine(folder, name);
        try
        {
            // shortcut: JPEG drops transparency; store PNG if transparent pictures should show the theme through.
            var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            encoder.Save(stream);
        }
        catch
        {
            Delete(name, folder);
            throw;
        }

        return name;
    }

    /// <summary>Delete a stored copy. Failure only leaves an unused file behind.</summary>
    internal static void Delete(string? name, string folder)
    {
        if (NormalizeName(name) is not { } file) return;
        try
        {
            File.Delete(Path.Combine(folder, file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("WinMon could not delete an unused background picture: {0}", ex.Message);
        }
    }

    /// <summary>Accept only names <see cref="Save"/> creates, so edited settings cannot reach other files.</summary>
    internal static string? NormalizeName(string? name)
    {
        return name is { Length: 47 } && name.StartsWith("background-", StringComparison.Ordinal) &&
               name.EndsWith(".jpg", StringComparison.Ordinal) && Guid.TryParseExact(name[11..43], "N", out _)
            ? name
            : null;
    }

    /// <summary>
    /// Picture opacity behind gauges and lists: a third of the chart's, reduced until muted text stays readable over
    /// the worst possible picture, pure white under a dark theme or pure black under a light one.
    /// </summary>
    internal static double PanelOpacity(double chartOpacity, bool light, Color panel, Color muted)
    {
        var worst = light ? Colors.Black : Colors.White;
        for (var opacity = chartOpacity / 3; opacity > 0; opacity -= 0.005)
            if (ChartPalettes.ContrastRatio(muted, Blend(panel, worst, opacity)) >= MinimumTextContrast)
                return opacity;
        return 0;
    }

    internal static Color Blend(Color under, Color over, double opacity)
    {
        return Color.FromRgb(Mix(under.R, over.R), Mix(under.G, over.G), Mix(under.B, over.B));

        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * opacity);
    }

    /// <summary>A theme color that lets the given share of what is behind it show through.</summary>
    internal static SolidColorBrush Tint(Color color, double pictureOpacity)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * (1 - pictureOpacity)),
            color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    internal static ImageBrush Fill(ImageSource image)
    {
        var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        brush.Freeze();
        return brush;
    }
}
