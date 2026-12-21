using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace WinMon.Controls;

internal static class ActionBarMenu
{
    internal static ContextMenu Create()
    {
        var menu = new ContextMenu();
        menu.SetResourceReference(Control.BackgroundProperty, "Raised");
        menu.SetResourceReference(Control.ForegroundProperty, "Text");
        return menu;
    }

    internal static void Open(Button button, ContextMenu? menu)
    {
        if (menu is null) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Top;
        menu.IsOpen = true;
    }

    /// <summary>Selects and focuses the row under a right click and returns it, or null when no row was hit.</summary>
    internal static T? SelectClickedRow<T>(ListBox rows, MouseButtonEventArgs e) where T : class
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(rows, source) is not ListBoxItem item) return null;
        item.IsSelected = true;
        item.Focus();
        return item.DataContext as T;
    }

    /// <summary>
    /// The row a context menu opens for: the selection when the keyboard opened it, otherwise the row under the
    /// pointer, otherwise the row last right-clicked.
    /// </summary>
    internal static T? MenuRow<T>(ListBox rows, ContextMenuEventArgs e, T? clicked) where T : class
    {
        return e.CursorLeft < 0 ? rows.SelectedItem as T :
            e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(rows, source) is ListBoxItem item ? item.DataContext as T : clicked;
    }

    /// <summary>Puts the action controls beside the selection summary when both fit, otherwise below it.</summary>
    internal static void Arrange(Grid bar, FrameworkElement controls, double width, double summaryWidth,
        ref bool? wide)
    {
        controls.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var fits = width >= controls.DesiredSize.Width - ActionDrawer.CollapseButtonSpace + summaryWidth;
        if (wide == fits) return;
        wide = fits;
        bar.ColumnDefinitions[1].Width = fits ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(controls, fits ? 0 : 1);
        Grid.SetColumn(controls, fits ? 1 : 0);
        controls.Margin = fits ? new Thickness() : new Thickness(0, 6, 0, 0);
    }

    /// <summary>Matches the column headers to the row viewport, including its scrollbar gutter.</summary>
    internal static bool MatchHeaders(ScrollChangedEventArgs e, FrameworkElement headerScroll,
        FrameworkElement headers)
    {
        if (e.OriginalSource is not ScrollViewer scroll || scroll.ViewportWidth <= 0) return false;
        headerScroll.Width = scroll.ViewportWidth;
        headers.Width = Math.Max(headers.MinWidth, scroll.ViewportWidth - headers.Margin.Left - headers.Margin.Right);
        return true;
    }
}
