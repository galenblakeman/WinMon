using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinMon.Ai;

namespace WinMon.Tests.ModelEval;

/// <summary>
/// One question for a local model. With <see cref="Calls"/> it tests which reads the model asks for; with
/// <see cref="Reading"/> it tests the answer the model gives from that reading.
/// </summary>
internal sealed partial record ModelEvalCase(string Id, string Question)
{
    /// <summary>Kept for one check of the chosen model. Development runs leave these out.</summary>
    public bool Final { get; init; }
    /// <summary>Accepted sets of reads. An empty set accepts an answer without a read.</summary>
    public JsonElement[][]? Calls { get; init; }
    /// <summary>Readings the model already asked for in earlier rounds.</summary>
    public string[] Prior { get; init; } = [];
    public string? Reading { get; init; }
    /// <summary>Text the answer needs. A bar separates accepted alternatives.</summary>
    public string[] Must { get; init; } = [];
    /// <summary>The reading does not hold the answer, so the reply has to say that.</summary>
    public bool Missing { get; init; }
    /// <summary>Numbers the answer may work out from the reading.</summary>
    public double[] Derived { get; init; } = [];

    internal bool NeedsRead => Calls is { } calls && calls.All(reads => reads.Length > 0);
    internal string Kind => Reading is not null ? "answer" : NeedsRead ? "tool" : "no-tool";

    // Every read except Both, which the flags of the single reads already cover.
    internal static readonly AiDataSources Offered = Enum.GetValues<AiDataSources>().Aggregate((all, source) => all | source);

    internal static ModelEvalCase[] Load() => JsonSerializer.Deserialize<ModelEvalCase[]>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ModelEval", "questions.json")), JsonSerializerOptions.Web)!;

    /// <summary>What WinMon sends for this question: the messages, the reads on offer and any earlier rounds.</summary>
    internal (AiMessage[] Messages, AiDataSources Available, AiDataRound[]? Rounds) Request(
        IReadOnlyDictionary<string, ModelEvalReading> readings)
    {
        if (Reading is null)
            return ([new("user", Question)], Offered, Prior.Length == 0 ? null : Prior.Select(name => Round(readings[name])).ToArray());
        var reading = readings[Reading];
        var source = ReadCall(reading.Arguments).Request.Sources;
        if (!reading.AlwaysDirect && AiDataIntent.IdentifyRequests(Question).All(request => request.Sources != source))
            // The model asked for this reading. As in the last round, no more reads are on offer.
            return ([new("user", Question)], AiDataSources.None, [Round(reading)]);
        return ([new("user", $"{Question}\n\n{AiDataTool.AnswerGuidance(source)}\n\n{reading.Text}")], AiDataSources.None, null);
    }

    internal static AiDataCall ReadCall(string arguments) =>
        new AiDataTool(Offered).Read([new AiToolCall("call_1", "read_winmon_data", arguments)])[0];

    private static AiDataRound Round(ModelEvalReading reading) => new([new(ReadCall(reading.Arguments), reading.Text)]);

    /// <summary>What is wrong with a reply, or nothing when it passes.</summary>
    internal string[] Grade(string reply, IReadOnlyList<AiDataCall> calls, IReadOnlyDictionary<string, ModelEvalReading> readings,
        bool retry = false) => Calls is not null ? GradeCalls(reply, calls, retry) : GradeAnswer(reply, calls, readings[Reading!].Text).ToArray();

    private string[] GradeCalls(string reply, IReadOnlyList<AiDataCall> calls, bool retry)
    {
        if (calls.FirstOrDefault(call => call.Rejection is not null) is { } refused) return [$"refused call {refused.RawArguments}"];
        if (calls.Count == 0 && string.IsNullOrWhiteSpace(reply)) return ["empty reply"];
        var made = calls.Select(call => Meaning(call.Request, retry)).ToArray();
        if (Array.FindIndex(made, read => read is null) is >= 0 and var unclear) return [$"unusable period for {calls[unclear].Request}"];
        return Calls!.Any(reads => made.ToHashSet().SetEquals(reads.Select(read => Meaning(ReadCall(read.GetRawText()).Request, retry))))
            ? [] : [calls.Count == 0 ? "no read" : "wrong read: " + string.Join("; ", calls.Select(call => AiDataTool.Arguments(call.Request)))];
    }

    /// <summary>
    /// The read WinMon would run. It resolves most periods from the question, so different arguments can mean the same read.
    /// Null means WinMon could not tell the period.
    /// </summary>
    internal (AiSkillRequest, AiQuestionRange)? Meaning(AiSkillRequest request, bool retry = false)
    {
        var range = Prior.Length == 0 && !retry
            ? AiQuestionRange.Resolve(request, Question, ModelEvalReadings.Now, TimeZoneInfo.Local)
            : AiQuestionRange.ResolveModelRequest(request, Question, ModelEvalReadings.Now, TimeZoneInfo.Local);
        if (range is not { } resolved) return null;
        var application = request.Application?.ToLowerInvariant();
        if (application?.EndsWith(".exe", StringComparison.Ordinal) == true) application = application[..^4];
        return (request with { Application = application, HistoryTime = null, HistoryMinutes = null, HistoryInterval = false }, resolved);
    }

    private IEnumerable<string> GradeAnswer(string reply, IReadOnlyList<AiDataCall> calls, string reading)
    {
        if (calls.Count > 0) yield return "asked for another read";
        if (string.IsNullOrWhiteSpace(reply)) yield return "empty reply";
        if (reply.Contains("<tool_call>", StringComparison.Ordinal)) yield return "wrote a tool call as text";
        foreach (var must in Must.Where(must => !Contains(reply, must))) yield return $"missing {must}";
        if (Missing && !Unavailable().IsMatch(reply)) yield return "did not say the value is unavailable";
        foreach (var number in InventedNumbers(reply, $"{Question}\n{reading}")) yield return $"invented {number}";
    }

    internal static bool Contains(string text, string alternatives) => alternatives.Split('|')
        .Any(part => Plain(text).Contains(Plain(part), StringComparison.OrdinalIgnoreCase));

    // Models drop thousands separators, use narrow spaces and add Markdown emphasis.
    private static string Plain(string text) =>
        Regex.Replace(Regex.Replace(text, @"(?<=\d),(?=\d{3})", ""), @"[\s*`]+", " ").Replace('’', '\'');

    /// <summary>Numbers in the reply that are not in the source, at the precision the reply uses.</summary>
    private IEnumerable<string> InventedNumbers(string reply, string source)
    {
        var known = Numbers(Plain(source)).Where(number => !number.Contains(':'))
            .Select(number => double.Parse(number, CultureInfo.InvariantCulture)).Concat(Derived).ToList();
        var times = Numbers(Plain(source)).Where(number => number.Contains(':')).ToArray();
        // WinMon writes durations as 0:30:00, which a reply can fairly call 30 minutes.
        foreach (var time in times.Where(time => time.IndexOf(':') == 1))
            if (TimeSpan.TryParse(time, CultureInfo.InvariantCulture, out var span))
                known.AddRange(new double[] { span.Hours, span.Minutes, span.Seconds, span.TotalMinutes, span.TotalSeconds }.Where(part => part > 0));
        // MB to GB and the like, from two digits up so that small numbers do not match by chance.
        var converted = known.SelectMany(item => new[] { item * 1000, item / 1000, item * 1024, item / 1024 }).ToArray();
        var text = AfternoonTime().Replace(Plain(ListMarker().Replace(reply, "")), match => TimeOnly.TryParse(
            match.Value.Replace(".", ""), CultureInfo.InvariantCulture, out var time) ? time.ToString("HH:mm", CultureInfo.InvariantCulture) : match.Value);
        foreach (var number in Numbers(text).Distinct())
        {
            if (number.Contains(':'))
            {
                if (!times.Any(time => time.StartsWith(number.PadLeft(5, '0'), StringComparison.Ordinal))) yield return number;
                continue;
            }
            var value = double.Parse(number, CultureInfo.InvariantCulture);
            var digits = Math.Min(number.Length - number.IndexOf('.') - 1, 15);
            if (!number.Contains('.')) digits = 0;
            var candidates = number.Replace(".", "").TrimStart('0').Length > 1 ? known.Concat(converted) : known;
            if (!candidates.Any(item => Math.Abs(Math.Round(item, digits, MidpointRounding.AwayFromZero) - value) < 1e-9 ||
                                        Math.Abs(Math.Round(item, digits) - value) < 1e-9)) yield return number;
        }
    }

    private static IEnumerable<string> Numbers(string text) => Number().Matches(text).Select(match => match.Value);

    // Skips digits inside names and hexadecimal codes, such as D3D12 and 0xC0000005.
    [GeneratedRegex(@"(?<![\w.:])\d+(?:(?::\d{2})+|\.\d+)?(?![\d:]|x[0-9A-F])", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    [GeneratedRegex(@"^[\s|#*-]*\d{1,2}[*\s]*[.)|]\s", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ListMarker();

    [GeneratedRegex(@"\b\d{1,2}:\d{2}(?::\d{2})?\s*[ap]\.?m\b\.?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AfternoonTime();

    [GeneratedRegex(@"\b(?:unavailable|unknown|missing|unable|cannot|can't|couldn't|isn't|aren't|wasn't|weren't|doesn't|don't|didn't|" +
        @"rather than|not|no|none|without|disabled)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Unavailable();
}
