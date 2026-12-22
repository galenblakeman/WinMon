using System.Windows;
using System.Windows.Media;

namespace WinMon.Controls;

/// <summary>Bars of recorded bytes on the row's own scale. Null means unrecorded time and stays empty.</summary>
internal sealed class TrafficBars : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values),
        typeof(IReadOnlyList<long?>), typeof(TrafficBars),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush),
        typeof(TrafficBars), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IdleFillProperty = DependencyProperty.Register(nameof(IdleFill),
        typeof(Brush), typeof(TrafficBars),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<long?>? Values
    {
        get => (IReadOnlyList<long?>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public Brush? IdleFill
    {
        get => (Brush?)GetValue(IdleFillProperty);
        set => SetValue(IdleFillProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        // The whole area answers the pointer, so the tooltip also opens over gaps.
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Values is not { Count: > 0 } values || ActualWidth <= 0 || ActualHeight <= 0) return;
        var peak = values.Max() ?? 0;
        var slot = ActualWidth / values.Count;
        var width = Math.Max(1, slot - 1);
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] is not { } value) continue;
            var height = value > 0 && peak > 0 ? Math.Max(2, ActualHeight * value / peak) : 1;
            drawingContext.DrawRectangle(value > 0 ? Fill : IdleFill, null,
                new Rect(i * slot, ActualHeight - height, width, height));
        }
    }
}
