using Spectre.Console;

namespace MonCore.Terminal;

public static class TerminalTableRenderer
{
    public static void Render(TerminalTable report, TextWriter output, bool noColor)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(output);
        var redirected = Console.IsOutputRedirected || !ReferenceEquals(output, Console.Out);
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output), Ansi = redirected ? AnsiSupport.No : AnsiSupport.Detect,
            ColorSystem = noColor || Environment.GetEnvironmentVariable("NO_COLOR") is not null
                ? ColorSystemSupport.NoColors
                : ColorSystemSupport.Detect,
            Interactive = InteractionSupport.No
        });
        var table = new Table();
        foreach (var column in report.Columns) table.AddColumn(Markup.Escape(TerminalText.SafeText(column)));
        foreach (var row in report.Rows)
            table.AddRow(row.Cells.Select(cell => Markup.Escape(TerminalText.SafeText(cell))).ToArray());
        console.Write(table);
        console.WriteLine(TerminalText.SafeText(report.Note));
    }
}
