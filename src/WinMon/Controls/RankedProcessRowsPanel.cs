using System.Windows;
using System.Windows.Controls;

namespace WinMon.Controls;

/// <summary>Stacks process rows in visual rank order inside a pixel-scrolling viewport.</summary>
public sealed class RankedProcessRowsPanel : StackPanel
{
    protected override Size ArrangeOverride(Size arrangeSize)
    {
        // Panel exposes children in ZIndex order to rendering, keyboard navigation and automation.
        double top = 0;
        for (var i = 0; i < VisualChildrenCount; i++)
        {
            var child = (UIElement)GetVisualChild(i);
            var desired = child.DesiredSize;
            child.Arrange(new Rect(0, top, Math.Max(arrangeSize.Width, desired.Width), desired.Height));
            top += desired.Height;
        }

        return arrangeSize;
    }
}