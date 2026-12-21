using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WinMon.Ai;
using WinMon.Preferences;

namespace WinMon;

public partial class MainWindow
{
    internal const double DashboardMinimumWidth = 600;
    private const double AskAiResizeStep = 10;
    private double? _askAiDragWidth;
    private (double VisibleWidth, double X) _askAiDragStart;

    internal AskAiController AskAi { get; }

    private void OnToggleAskAi(object sender, RoutedEventArgs args)
    {
        if (!_preferences.Ai.Enabled || CompactMode || IsClosing) return;
        if (AskAiDock.IsVisible)
        {
            AskAi.CloseAskAi();
            AskAiButton.Focus();
            return;
        }

        AskAi.OpenAskAi();
    }

    private void OnAskAiHostVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is false) AskAi.CloseAskAi();
    }

    private void OnAskAiHostSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (AskAiDock is { Visibility: Visibility.Visible }) ArrangeAskAiDock();
    }

    internal void ArrangeAskAiDock() =>
        AskAiDock.Width = ClampAskAiWidth(_askAiDragWidth ?? _preferences.AskAiPanelWidth);

    private double AskAiWidthLimit =>
        Math.Clamp(FullView.ActualWidth - DashboardMinimumWidth,
            MonitorPreferences.AskAiMinimumWidth, MonitorPreferences.AskAiMaximumWidth);

    private double ClampAskAiWidth(double width) => Math.Clamp(width, MonitorPreferences.AskAiMinimumWidth, AskAiWidthLimit);

    private void OnAskAiResizeStarted(object sender, DragStartedEventArgs args)
    {
        _askAiDragStart = (AskAiDock.Width, Mouse.GetPosition(FullView).X);
        _askAiDragWidth = null;
    }

    private void OnAskAiResizeDelta(object sender, DragDeltaEventArgs args)
    {
        _askAiDragWidth = ClampAskAiWidth(_askAiDragStart.VisibleWidth + _askAiDragStart.X -
            Mouse.GetPosition(FullView).X);
        ArrangeAskAiDock();
    }

    private void OnAskAiResizeCompleted(object sender, DragCompletedEventArgs args)
    {
        if (!args.Canceled && _askAiDragWidth.HasValue && AskAiDock.Width != _askAiDragStart.VisibleWidth)
            _preferences = _preferences with { AskAiPanelWidth = AskAiDock.Width };
        _askAiDragWidth = null;
        ArrangeAskAiDock();
    }

    private void OnAskAiResizeKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Left or Key.Right)) return;
        var width = ClampAskAiWidth(AskAiDock.Width + (args.Key == Key.Left ? AskAiResizeStep : -AskAiResizeStep));
        if (width != AskAiDock.Width)
        {
            _preferences = _preferences with { AskAiPanelWidth = width };
            ArrangeAskAiDock();
        }
        args.Handled = true;
    }
}
