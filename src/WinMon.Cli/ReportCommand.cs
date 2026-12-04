using System.CommandLine;
using System.Globalization;
using System.Text.Json;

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
        var option = new Option<string>("--format")
            { Description = Strings.CliFormat, DefaultValueFactory = _ => "table" };
        option.AcceptOnlyFromAmong("table", "json");
        return option;
    }

    internal static Option<int> Count(string name, string description, int fallback, int minimum, int maximum)
    {
        var option = new Option<int>(name) { Description = description, DefaultValueFactory = _ => fallback };
        option.Validators.Add(result =>
        {
            if (int.TryParse(result.Tokens.LastOrDefault()?.Value, out var value) &&
                (value < minimum || value > maximum))
                result.AddError($"{name}: {minimum}–{maximum}");
        });
        return option;
    }

    internal static void SetAction(Command command, TextWriter error,
        Func<ParseResult, CancellationToken, Task<int>> action)
    {
        command.SetAction(async (result, token) =>
        {
            try
            {
                return await action(result, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return 130;
            }
            catch (Exception ex)
            {
                await error.WriteLineAsync(string.Format(CultureInfo.CurrentCulture, Strings.CliFailed,
                    SnapshotReport.SafeText(ex.Message)));
                return 1;
            }
        });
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