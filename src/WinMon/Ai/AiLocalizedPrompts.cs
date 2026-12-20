using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Ai;

internal static partial class AiLocalizedPrompts
{
    private sealed record Template(Regex Pattern, string English, int FieldCount);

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
            var match = template.Pattern.Match(text);
            if (!match.Success) continue;
            var fields = new object[template.FieldCount];
            for (var index = 0; index < fields.Length; index++)
                fields[index] = match.Groups[$"field{index}"].Value;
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

                var pattern = Field().Replace(Regex.Escape(translation), match => $"(?<field{match.Groups[1].Value}>.+?)");
                templates.Add(new(new Regex($@"\A{pattern}\z", RegexOptions.NonBacktracking), original, fieldCount));
            }
        }
        return (questions, templates);
    }

    // Regex.Escape also adds a backslash before each opening brace.
    [GeneratedRegex(@"\\?\{([0-9]+)\}")]
    private static partial Regex Field();
}
