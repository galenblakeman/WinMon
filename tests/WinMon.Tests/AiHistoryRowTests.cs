using System.Globalization;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiHistoryRowTests
{
    [Test]
    public void DateLabelsUseLocalCalendarDaysAndTheCurrentCulture()
    {
        var updated = new DateTimeOffset(new DateTime(2026, 12, 19, 0, 15, 0, DateTimeKind.Local));
        var date = DateOnly.FromDateTime(updated.LocalDateTime);
        var chat = Chat(updated);

        Assert.That(new AiHistoryRow(chat, date).DayLabel, Is.EqualTo(Strings.AiHistoryToday));
        Assert.That(new AiHistoryRow(chat, date.AddDays(1)).DayLabel, Is.EqualTo(Strings.AiHistoryYesterday));
        Assert.That(new AiHistoryRow(chat, date.AddDays(2)).DayLabel,
            Is.EqualTo(date.ToString("D", CultureInfo.CurrentCulture)));
    }

    [Test]
    public void RowShowsTheWholeQuestionAndProviderWithLocalTime()
    {
        var updated = new DateTimeOffset(new DateTime(2026, 12, 19, 14, 59, 0, DateTimeKind.Local));
        var chat = Chat(updated);
        var date = DateOnly.FromDateTime(updated.LocalDateTime);
        var row = new AiHistoryRow(chat, date);
        var withOrigin = new AiHistoryRow(chat with
        {
            Messages = [chat.Messages[0], chat.Messages[1] with { Origin = new("demo-model", "OpenAI") }]
        }, date);

        Assert.That(row.Question, Is.EqualTo("First line Second line"));
        Assert.That(row.DeleteLabel, Is.EqualTo(Strings.Format(Strings.AiDeleteChatNamed, row.Question)));
        Assert.That(row.Details, Is.EqualTo($"LM Studio · {updated.LocalDateTime:t}"));
        Assert.That(withOrigin.Details, Is.EqualTo($"OpenAI · {updated.LocalDateTime:t}"));
        Assert.That(new AiHistoryRow(chat with { Provider = null }, date).Details,
            Is.EqualTo($"{Strings.AiDataModeOnDevice} · {updated.LocalDateTime:t}"));
    }

    private static AiSavedChat Chat(DateTimeOffset updated) =>
        new(Guid.NewGuid(), updated, AiProvider.LmStudio,
            [new("user", "First line\r\nSecond line", null, null), new("assistant", "Reply", null, null)]);
}
