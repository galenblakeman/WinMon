using System.CommandLine;

namespace MonCore.Terminal;

/// <summary>Common parser options and error/cancellation behavior supplied with host-owned text.</summary>
public static class TerminalCommandSupport
{
    public static Option<string> Format(string description)
    {
        var option = new Option<string>("--format")
            { Description = description, DefaultValueFactory = _ => "table" };
        option.AcceptOnlyFromAmong("table", "json");
        return option;
    }

    public static Option<int> Count(string name, string description, int fallback, int minimum, int maximum)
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

    public static void SetAction(Command command, TextWriter error,
        Func<ParseResult, CancellationToken, Task<int>> action, Func<Exception, string> formatError)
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
                await error.WriteLineAsync(formatError(ex));
                return 1;
            }
        });
    }
}
