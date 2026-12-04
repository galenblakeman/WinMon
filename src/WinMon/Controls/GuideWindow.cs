using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace WinMon.Controls;

internal sealed partial class GuideWindow : Window
{
    internal sealed record Position(int TopicIndex, double VerticalOffset);

    internal GuideWindow(Position? position = null)
    {
        InitializeComponent();
        WindowTheme.Attach(this);
        GuideTopics.SelectedIndex = position?.TopicIndex ?? 1;
        Loaded += (_, _) =>
        {
            GuideTopics.ScrollIntoView(GuideTopics.SelectedItem);
            if (position is not null) GuideScroll.ScrollToVerticalOffset(position.VerticalOffset);
        };
    }

    internal Position? LastPosition { get; private set; }
    internal string? SelectedAction { get; private set; }

    protected override void OnClosing(CancelEventArgs e)
    {
        LastPosition = new Position(GuideTopics.SelectedIndex, GuideScroll.VerticalOffset);
        base.OnClosing(e);
    }

    private void OnTopicChanged(object sender, SelectionChangedEventArgs e)
    {
        GuideScroll?.ScrollToTop();
    }

    private void OnTopicLayoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var stacked = e.NewSize.Width < 620;
        TopicListColumn.Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(236);
        TopicDetailColumn.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        TopicListRow.Height = stacked ? new GridLength(120) : new GridLength(1, GridUnitType.Star);
        TopicDetailRow.Height = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(GuideScroll, stacked ? 1 : 0);
        Grid.SetColumn(GuideScroll, stacked ? 0 : 1);
        GuideScroll.Margin = stacked ? new Thickness(0, 10, 0, 0) : new Thickness(18, 0, 0, 0);
    }

    private void OnAction(object sender, RoutedEventArgs e)
    {
        SelectedAction = (string)((Button)sender).Tag;
        Close();
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        Close();
    }
}