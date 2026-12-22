using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace WinMon.Controls;

/// <summary>Renders chat formatting as native text. Provider content stays inert.</summary>
internal static partial class AiReplyText
{
    private static readonly FontFamily CodeFont = new("Consolas");

    public static readonly DependencyProperty LineProperty = DependencyProperty.RegisterAttached(
        "Line", typeof(AiChatLine), typeof(AiReplyText), new PropertyMetadata(null, OnLineChanged));

    public static AiChatLine? GetLine(TextBlock target) => (AiChatLine?)target.GetValue(LineProperty);
    public static void SetLine(TextBlock target, AiChatLine? value) => target.SetValue(LineProperty, value);

    private static void OnLineChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var block = (TextBlock)target;
        if (args.NewValue is AiChatLine { IsReply: true } reply)
            Render(block, reply.Text);
        else
            block.Text = (args.NewValue as AiChatLine)?.Text ?? "";
    }

    internal static void Render(TextBlock block, string text)
    {
        // A shown TextBlock re-reads all of its text on every inline it gains, so build the reply apart and add it once.
        var content = new Span();
        var inlines = content.Inlines;
        using var reader = new System.IO.StringReader(text);
        string? fence = null;
        var needsBreak = false;
        while (reader.ReadLine() is { } line)
        {
            if (IsFence(line, ref fence)) continue;
            if (needsBreak) inlines.Add(new LineBreak());
            needsBreak = true;
            AppendLine(inlines, line, fence is not null, block.FontSize);
        }

        block.Inlines.Clear();
        block.Inlines.Add(content);
    }

    /// <summary>True for a line that opens or closes a code block, which isn't shown.</summary>
    internal static bool IsFence(string line, ref string? fence)
    {
        var marker = Fence().Match(line);
        if (!marker.Success || fence is not null &&
            (marker.Value[0] != fence[0] || marker.Length < fence.Length || !line.AsSpan(marker.Length).Trim().IsEmpty))
            return false;
        fence = fence is null ? marker.Value : null;
        return true;
    }

    internal static void AppendLine(InlineCollection inlines, string line, bool code, double fontSize)
    {
        if (code)
        {
            inlines.Add(new Run(line) { FontFamily = CodeFont });
            return;
        }

        var heading = Heading().Match(line);
        if (heading.Success)
        {
            var title = new Bold { FontSize = fontSize + 2 };
            AppendInline(title.Inlines, line[heading.Length..]);
            inlines.Add(title);
            return;
        }

        var list = ListMarker().Match(line);
        if (list.Success)
        {
            inlines.Add(new Run(list.Groups["number"].Success
                ? list.Groups["number"].Value + "  "
                : "•  "));
            line = line[list.Length..];
        }
        AppendInline(inlines, line);
    }

    private static void AppendInline(InlineCollection inlines, string text, bool emphasis = true)
    {
        var start = 0;
        foreach (Match token in InlineToken().Matches(text))
        {
            if (token.Index > start) inlines.Add(new Run(text[start..token.Index]));
            start = token.Index + token.Length;
            var groups = token.Groups;
            if (groups["code"].Success)
                inlines.Add(new Run(groups["code"].Value) { FontFamily = CodeFont });
            else if (groups["escaped"].Success)
                inlines.Add(new Run(groups["escaped"].Value));
            else if (groups["label"].Success)
            {
                var label = groups["label"].Value;
                var address = groups["address"].Value;
                inlines.Add(new Run(label.Length == 0 ? address : $"{label} ({address})"));
            }
            else if (emphasis)
            {
                var strong = groups["bold"].Success ? groups["bold"] : groups["strong"];
                var italic = groups["italic"].Success ? groups["italic"] : groups["em"];
                Span span = strong.Success ? new Bold() : new Italic();
                AppendInline(span.Inlines, strong.Success ? strong.Value : italic.Value, emphasis: false);
                inlines.Add(span);
            }
            else
                inlines.Add(new Run(token.Value));
        }
        if (start < text.Length) inlines.Add(new Run(text[start..]));
    }

    [GeneratedRegex("""^(?:`{3,}|~{3,})""", RegexOptions.NonBacktracking)]
    private static partial Regex Fence();

    [GeneratedRegex(@"^ {0,3}#{1,6}[ \t]+", RegexOptions.NonBacktracking)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^ {0,3}(?:[-+*]|(?<number>[0-9]{1,9}[.)]))[ \t]+", RegexOptions.NonBacktracking)]
    private static partial Regex ListMarker();

    [GeneratedRegex("""\\(?<escaped>[`*_#\[\]\\])|`(?<code>[^`]+)`|!?\[(?<label>[^\]]*)\]\((?<address>[^)\s]+)\)|\*\*(?<bold>[^*]+)\*\*|__(?<strong>[^_]+)__|\*(?<italic>[^*\s][^*]*?)\*|\b_(?<em>[^_\s][^_]*?)_\b""",
        RegexOptions.NonBacktracking)]
    private static partial Regex InlineToken();
}
