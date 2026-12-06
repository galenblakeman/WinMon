using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using MonCore.Headless;
using MonCore.Monitoring;

namespace WinMon.Cli;

internal static class UsageArchiveCommand
{
    internal static Command Create(TextWriter output, TextWriter error, TimeProvider? clock = null)
    {
        var file = new Option<string>("--file")
        {
            Description = Strings.CliArchiveFile,
            DefaultValueFactory = _ =>
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMon",
                    "usage-history.json")
        };
        var days = new Option<int>("--days") { Description = Strings.CliArchiveDays, DefaultValueFactory = _ => 1 };
        days.Validators.Add(result =>
        {
            if (int.TryParse(result.Tokens.LastOrDefault()?.Value, out var n) && n is not (1 or 7))
                result.AddError(Strings.CliArchiveDays);
        });
        var ending = new Option<string>("--ending") { Description = Strings.CliArchiveEnding };
        ending.Validators.Add(result =>
        {
            if (result.Tokens.LastOrDefault()?.Value is { } value &&
                !DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                result.AddError(Strings.CliArchiveEnding);
        });
        var format = new Option<string>("--format")
            { Description = Strings.CliFormat, DefaultValueFactory = _ => "table" };
        format.AcceptOnlyFromAmong("table", "json");
        var noColor = new Option<bool>("--no-color") { Description = Strings.CliNoColor };
        var command = new Command("usage-history", Strings.CliUsageHistory) { file, days, ending, format, noColor };
        ReportCommand.SetAction(command, error, async (result, token) =>
        {
            var date = result.GetValue(ending) is { } explicitDate
                ? DateOnly.ParseExact(explicitDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                : (DateOnly?)null;
            if (date is { } supplied && (supplied.DayNumber < result.GetValue(days) || supplied == DateOnly.MaxValue))
            {
                await error.WriteLineAsync(Strings.CliArchiveEnding);
                return 1;
            }

            var archive = await new CommittedUsageArchiveProvider().ReadAsync(result.GetValue(file)!,
                result.GetResult(file) is { Implicit: false }, token);
            var last = date ?? archive.CalendarDate((clock ?? TimeProvider.System).GetUtcNow());
            var (period, observedSeconds) = archive.Query(last.AddDays(1 - result.GetValue(days)), last);
            token.ThrowIfCancellationRequested();
            if (result.GetValue(format) == "json")
                await output.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    schemaVersion = 1, timeZone = archive.TimeZoneId,
                    period.Since, period.Latest,
                    ObservedSeconds = observedSeconds, period.MachineBusyTicks, period.NotAttributedTicks,
                    complete = false, apps = period.Apps.Select(a => new
                    {
                        a.Name, a.AppName, a.ImagePath,
                        a.CpuTicks, a.IoBytes, a.GpuSeconds, dailyLifetimeObservations = a.Lifetimes,
                        running = (int?)null,
                        lastActiveUtc = a.LastActive?.Timestamp.ToUniversalTime()
                    })
                }, SnapshotReport.JsonOptions));
            else
                ActivityCommands.Render(UsageTab.Build(period.Apps, period.Since, period.MachineBusyTicks,
                        period.Latest, 0, "", false, 0, true) with
                    {
                        Note = Strings.Format(Strings.UsageArchiveObserved, observedSeconds)
                    }, output, result.GetValue(noColor));
            return 0;
        });
        return command;
    }
}
