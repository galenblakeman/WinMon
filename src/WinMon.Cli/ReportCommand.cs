using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using MonCore.Terminal;

namespace WinMon.Cli;

internal static class ReportCommand
{
    internal static string DataPath(string file)
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMon", file);
    }

    internal static Option<string> Format()
    {
        return TerminalCommandSupport.Format(Strings.CliFormat);
    }

    internal static Option<int> Days(string description)
    {
        var days = new Option<int>("--days") { Description = description, DefaultValueFactory = _ => 1 };
        days.Validators.Add(result =>
        {
            if (int.TryParse(result.Tokens.LastOrDefault()?.Value, out var value) && value is not (1 or 7))
                result.AddError(Strings.CliArchiveDays);
        });
        return days;
    }

    internal static void SetAction(Command command, TextWriter error,
        Func<ParseResult, CancellationToken, Task<int>> action)
    {
        TerminalCommandSupport.SetAction(command, error, action,
            ex => string.Format(CultureInfo.CurrentCulture, Strings.CliFailed,
                SnapshotReport.SafeText(ex.Message)));
    }

    internal static Task Json(TextWriter output, object value)
    {
        return output.WriteLineAsync(JsonSerializer.Serialize(value, SnapshotReport.JsonOptions));
    }

    internal static string Number(double? number)
    {
        return number?.ToString("0.##", CultureInfo.CurrentCulture) ?? Strings.MissingReading;
    }
}
