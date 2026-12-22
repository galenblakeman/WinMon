using System.Globalization;

namespace WinMon.Ai;

/// <summary>Resolves unambiguous follow-ups to the retained observation recorded with an earlier reply.</summary>
internal static class AiObservationReference
{
    internal static AiSkillRequest? Resolve(string question, IReadOnlyList<AiMessage> conversation)
    {
        if (!RefersToSameObservation(question)) return null;
        var lead = conversation.LastOrDefault(message => message.Lead?.Time is not null)?.Lead;
        if (lead?.Time is not { } timestamp) return null;
        var utc = timestamp.ToUniversalTime();
        var start = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, utc.Second, TimeSpan.Zero);
        return new AiSkillRequest(AiDataSources.DetailedHistory,
            Start: start.ToString("O", CultureInfo.InvariantCulture),
            End: start.AddSeconds(1).ToString("O", CultureInfo.InvariantCulture));
    }

    private static bool RefersToSameObservation(string question) =>
        question.Contains("same time", StringComparison.OrdinalIgnoreCase) ||
        question.Contains("same second", StringComparison.OrdinalIgnoreCase) ||
        question.Contains("that spike", StringComparison.OrdinalIgnoreCase) ||
        question.Contains("that peak", StringComparison.OrdinalIgnoreCase) ||
        question.Contains("what happened then", StringComparison.OrdinalIgnoreCase) ||
        question.Contains("associated with that peak", StringComparison.OrdinalIgnoreCase);
}
