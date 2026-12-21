using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiHistoryRowTests
{
    [Test]
    [Apartment(ApartmentState.STA)]
    public void HistoryScrollsWithinOneDayWhenItsRowsOverflow()
    {
        var updated = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(updated.LocalDateTime);
        var rows = Enumerable.Range(0, 20).Select(_ => new AiHistoryRow(AiSavedChatSummary.From(Chat(updated)), today)).ToArray();
        var view = new ListCollectionView(rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AiHistoryRow.Day)));
        var window = new AiHistoryWindow(new AiChatHistory("unused.json"), () => { }, _ => { });
        try
        {
            window.Chats.ItemsSource = view;
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(400, 300));
            content.Arrange(new Rect(0, 0, 400, 300));
            content.UpdateLayout();
            var scroll = (ScrollViewer)window.Chats.Template.FindName("HistoryScroll", window.Chats);
            Assert.That(view.Groups, Has.Count.EqualTo(1));
            Assert.That(scroll.ScrollableHeight, Is.GreaterThan(100));
            Assert.That(scroll.ComputedVerticalScrollBarVisibility, Is.EqualTo(Visibility.Visible));

            scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
            {
                RoutedEvent = Mouse.MouseWheelEvent
            });
            content.UpdateLayout();
            Assert.That(scroll.VerticalOffset, Is.GreaterThan(0));

            window.Chats.ScrollIntoView(rows[^1]);
            content.UpdateLayout();
            var last = (ListBoxItem)window.Chats.ItemContainerGenerator.ContainerFromItem(rows[^1]);
            Assert.That(scroll.VerticalOffset, Is.GreaterThanOrEqualTo(scroll.ScrollableHeight - last.Margin.Bottom - 1));
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void DateLabelsUseLocalCalendarDaysAndTheCurrentCulture()
    {
        var updated = new DateTimeOffset(new DateTime(2026, 12, 19, 0, 15, 0, DateTimeKind.Local));
        var date = DateOnly.FromDateTime(updated.LocalDateTime);
        var chat = Chat(updated);

        Assert.That(new AiHistoryRow(AiSavedChatSummary.From(chat), date).DayLabel, Is.EqualTo(Strings.AiHistoryToday));
        Assert.That(new AiHistoryRow(AiSavedChatSummary.From(chat), date.AddDays(1)).DayLabel, Is.EqualTo(Strings.AiHistoryYesterday));
        Assert.That(new AiHistoryRow(AiSavedChatSummary.From(chat), date.AddDays(2)).DayLabel,
            Is.EqualTo(date.ToString("D", CultureInfo.CurrentCulture)));
    }

    [Test]
    public void RowShowsTheWholeQuestionAndProviderWithLocalTime()
    {
        var updated = new DateTimeOffset(new DateTime(2026, 12, 19, 14, 59, 0, DateTimeKind.Local));
        var chat = Chat(updated);
        var date = DateOnly.FromDateTime(updated.LocalDateTime);
        var row = new AiHistoryRow(AiSavedChatSummary.From(chat), date);
        var withOrigin = new AiHistoryRow(AiSavedChatSummary.From(chat with
        {
            Messages = [chat.Messages[0], chat.Messages[1] with { Origin = new("demo-model", "OpenAI") }]
        }), date);

        Assert.That(row.Question, Is.EqualTo("First line Second line"));
        Assert.That(row.DeleteLabel, Is.EqualTo(Strings.Format(Strings.AiDeleteChatNamed, row.Question)));
        Assert.That(row.Details, Is.EqualTo($"LM Studio · {updated.LocalDateTime:t}"));
        Assert.That(withOrigin.Details, Is.EqualTo($"OpenAI · {updated.LocalDateTime:t}"));
        Assert.That(new AiHistoryRow(AiSavedChatSummary.From(chat with { Provider = null }), date).Details,
            Is.EqualTo($"{Strings.AiDataModeOnDevice} · {updated.LocalDateTime:t}"));
    }

    private static AiSavedChat Chat(DateTimeOffset updated) =>
        new(Guid.NewGuid(), updated, AiProvider.LmStudio,
            [new("user", "First line\r\nSecond line", null, null), new("assistant", "Reply", null, null)]);
}
