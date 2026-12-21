using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Ai;

internal static partial class AiLocalizedPrompts
{
    /// <summary>A translated prompt split at its fields: one more literal than fields, with each field's number.</summary>
    private sealed record Template(string[] Literals, int[] Fields, string English, int FieldCount);

    private static readonly Lazy<(Dictionary<string, string> Questions, List<Template> Templates)> Translations =
        new(ReadTranslations);

    // Match the supplied wording and retain edited fields for the existing WinMon intent parsers.
    // Recognize all display languages so changing the language also works with drafts and saved chats.
    internal static string ForRouting(string prompt)
    {
        var (questions, templates) = Translations.Value;
        var text = prompt.Trim();
        if (questions.TryGetValue(text, out var english)) return english;
        foreach (var template in templates)
        {
            if (MatchTemplate(template.Literals, text) is not { } values) continue;
            var fields = new object[template.FieldCount];
            Array.Fill(fields, "");
            for (var index = 0; index < values.Length; index++)
                if (template.Fields[index] < fields.Length) fields[template.Fields[index]] = values[index];
            return string.Format(CultureInfo.InvariantCulture, template.English, fields);
        }
        return prompt;
    }

    private static (Dictionary<string, string>, List<Template>) ReadTranslations()
    {
        var questions = new Dictionary<string, string>(StringComparer.Ordinal);
        var templates = new List<Template>();
        var resources = Strings.ResourceManager;
        var english = resources.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!;
        var cultures = AppLanguages.Choices.Where(choice => choice.Name is not (AppLanguages.SystemDefault or "en"))
            .Select(choice => CultureInfo.GetCultureInfo(choice.Name)).ToArray();
        foreach (DictionaryEntry entry in english)
        {
            var key = (string)entry.Key;
            if (key != nameof(Strings.AiRecordingPrompt) &&
                !(key.EndsWith("Prompt", StringComparison.Ordinal) &&
                  (key.StartsWith("AiSuggestion", StringComparison.Ordinal) || key.StartsWith("AiInspect", StringComparison.Ordinal))))
                continue;

            var original = (string)entry.Value!;
            var fieldCount = Field().Count(original);
            foreach (var culture in cultures)
            {
                var translation = resources.GetString(key, culture)!;
                if (translation == original) continue;
                if (fieldCount == 0)
                {
                    questions.Add(translation, original);
                    continue;
                }

                var placeholders = Field().Matches(translation);
                var literals = new string[placeholders.Count + 1];
                var start = 0;
                for (var index = 0; index < placeholders.Count; index++)
                {
                    literals[index] = translation[start..placeholders[index].Index];
                    start = placeholders[index].Index + placeholders[index].Length;
                }
                literals[^1] = translation[start..];
                templates.Add(new(literals,
                    [.. placeholders.Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))],
                    original, fieldCount));
            }
        }
        return (questions, templates);
    }

    /// <summary>
    /// Matches <paramref name="text"/> as the literals with one lazy field between each pair, like
    /// <c>\A L0 (.+?) L1 … Ln \z</c>: each field takes at least one character, none spans a line break, and each
    /// takes the fewest characters that still let the rest match. Returns the fields in order, or null.
    /// </summary>
    /// <remarks>
    /// One NonBacktracking regex per template kept about 1 MiB of Unicode set tables each, 270 MiB for every
    /// language, while a backtracking regex can take cubic time on a long prompt. This takes O(fields × length).
    /// </remarks>
    internal static string[]? MatchTemplate(IReadOnlyList<string> literals, string text)
    {
        var last = literals.Count - 1;
        if (!text.StartsWith(literals[0], StringComparison.Ordinal) ||
            !text.EndsWith(literals[last], StringComparison.Ordinal)) return null;
        var length = text.Length;
        if (last == 0) return length == literals[0].Length ? [] : null;

        // A field that starts at q may end at p only if p <= lineEnd[q], the next line break.
        var lineEnd = new int[length + 1];
        lineEnd[length] = length;
        for (var index = length - 1; index >= 0; index--)
            lineEnd[index] = text[index] == '\n' ? index : lineEnd[index + 1];

        // ends[i][p] is the first position at or after p where field i can end with the rest still matching.
        var ends = new int[last][];
        for (var field = last - 1; field >= 0; field--)
        {
            var after = literals[field + 1];
            var next = ends[field] = new int[length + 2];
            next[length + 1] = int.MaxValue;
            for (var end = length; end >= 0; end--)
            {
                var rest = end + after.Length;
                var fits = text.AsSpan(end).StartsWith(after, StringComparison.Ordinal) &&
                           (field + 1 == last ? rest == length : CanStart(ends[field + 1], rest));
                next[end] = fits ? end : next[end + 1];
            }
        }

        var position = literals[0].Length;
        if (!CanStart(ends[0], position)) return null;
        var values = new string[last];
        for (var field = 0; field < last; field++)
        {
            var end = ends[field][position + 1];
            values[field] = text[position..end];
            position = end + literals[field + 1].Length;
        }

        return values;

        bool CanStart(int[] fieldEnds, int start) => start < length && fieldEnds[start + 1] <= lineEnd[start];
    }

    // Matches the escaped form too, where Regex.Escape adds a backslash before each opening brace.
    [GeneratedRegex(@"\\?\{([0-9]+)\}")]
    private static partial Regex Field();
}
