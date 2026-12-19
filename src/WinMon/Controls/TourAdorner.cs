using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace WinMon.Controls;

/// <summary>Keeps a non-modal callout beside a live control without intercepting clicks on the control.</summary>
internal sealed class TourAdorner : Adorner, IDisposable
{
    private const double Edge = 8;
    private const double Gap = 12;
    private readonly FrameworkElement _root;
    private readonly FrameworkElement _target;
    private readonly FrameworkElement _fallback;
    private readonly TourCallout _card;
    private readonly AdornerLayer _layer;
    private Rect _highlight = Rect.Empty;
    private Point _pointerStart;
    private Point _pointerEnd;

    internal TourAdorner(FrameworkElement root, FrameworkElement target, FrameworkElement fallback,
        TourCallout card, AdornerLayer layer) : base(root)
    {
        _root = root;
        _target = target;
        _fallback = fallback;
        _card = card;
        _layer = layer;
        AddVisualChild(card);
        AddLogicalChild(card);
        layer.Add(this);
        root.LayoutUpdated += TrackTarget;
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _card;
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;

    private Rect TargetBounds()
    {
        var target = _target.IsVisible && _target.IsDescendantOf(_root) ? _target : _fallback;
        if (!target.IsVisible || !target.IsDescendantOf(_root)) return Rect.Empty;
        return target.TransformToAncestor(_root).TransformBounds(new Rect(target.RenderSize));
    }

    private void TrackTarget(object? sender, EventArgs e)
    {
        if (TargetBounds() != _highlight) InvalidateArrange();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        _card.Measure(new Size(Math.Clamp(_root.ActualWidth - 2 * Edge, 1, 382), double.PositiveInfinity));
        return _root.RenderSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _highlight = TargetBounds();
        var size = _card.DesiredSize;
        var target = _highlight.IsEmpty ? new Rect(new Point(Edge, Edge), new Size(0, 0)) : _highlight;
        var maxX = Math.Max(Edge, finalSize.Width - size.Width - Edge);
        var maxY = Math.Max(Edge, finalSize.Height - size.Height - Edge);
        var x = Math.Clamp(target.Left, Edge, maxX);
        var y = target.Bottom + Gap;
        if (y > maxY) y = target.Top - size.Height - Gap;
        if (y < Edge)
        {
            if (target.Right + Gap <= maxX) x = target.Right + Gap;
            else if (target.Left - size.Width - Gap >= Edge) x = target.Left - size.Width - Gap;
            y = Math.Clamp(target.Top, Edge, maxY);
        }
        var frame = new Rect(new Point(x, y), size);
        var middleX = target.Left + target.Width / 2;
        var middleY = target.Top + target.Height / 2;
        _pointerStart = new Point(Math.Clamp(middleX, frame.Left, frame.Right),
            Math.Clamp(middleY, frame.Top, frame.Bottom));
        _pointerEnd = new Point(Math.Clamp(_pointerStart.X, target.Left, target.Right),
            Math.Clamp(_pointerStart.Y, target.Top, target.Bottom));
        _card.Arrange(frame);
        InvalidateVisual();
        return finalSize;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_highlight.IsEmpty) return;
        var accent = TryFindResource("Accent") as Brush ?? SystemColors.HighlightBrush;
        var pen = new Pen(accent, 2);
        drawingContext.DrawRoundedRectangle(null, pen, _highlight, 5, 5);
        if (!_highlight.Contains(_pointerStart)) drawingContext.DrawLine(pen, _pointerStart, _pointerEnd);
    }

    public void Dispose()
    {
        _root.LayoutUpdated -= TrackTarget;
        _layer.Remove(this);
        RemoveLogicalChild(_card);
        RemoveVisualChild(_card);
    }
}
