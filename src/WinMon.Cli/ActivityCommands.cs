using System.CommandLine;
using System.Text.Json;
using MonCore.Headless;
using MonCore.Monitoring;
using MonCore.Terminal;
using MonCore.Windows.Monitoring;

namespace WinMon.Cli;

internal static class ActivityCommands
{
    internal static Command Create(string name, Func<IFrameSource>? createSource, TextWriter output, TextWriter error,
        TimeProvider samplingClock)
    {
        var platform = new WindowsHeadlessCollectorProvider(createSource);
        var format = new Option<string>("--format")
            { Description = Strings.CliFormat, DefaultValueFactory = _ => "table" };
        format.AcceptOnlyFromAmong("table", "json");
        var filter = new Option<string>("--filter") { Description = Strings.CliFilter, DefaultValueFactory = _ => "" };
        var top = new Option<int>("--top") { Description = Strings.CliTop, DefaultValueFactory = _ => 20 };
        var duration = new Option<int>("--duration")
            { Description = Strings.CliCollectionSeconds, DefaultValueFactory = _ => 1 };
        var sort = new Option<string>("--sort")
        {
            Description = Strings.CliSort,
            DefaultValueFactory = _ => name == "usage" ? "cpu-time" : name == "connections" ? "pid" : "cpu"
        };
        var sorts = name switch
        {
            "usage" => new[] { "cpu-time", "io", "gpu-time", "processes", "last-active" },
            "services" => ["cpu", "memory", "io", "name"],
            _ => ["pid", "name"]
        };
        sort.AcceptOnlyFromAmong(sorts);
        var noColor = new Option<bool>("--no-color") { Description = Strings.CliNoColor };
        var command = new Command(name,
                name switch
                {
                    "services" => Strings.Services, "usage" => Strings.UsageTab, _ => Strings.ConnectionsTab
                })
            { format, filter, top, duration, sort, noColor };
        top.Validators.Add(result =>
        {
            if (int.TryParse(result.Tokens.LastOrDefault()?.Value, out var value) && value is < 0 or > 1000)
                result.AddError(Strings.CliCollectionRange);
        });
        duration.Validators.Add(result =>
        {
            if (int.TryParse(result.Tokens.LastOrDefault()?.Value, out var value) && value is < 1 or > 60)
                result.AddError(Strings.CliCollectionRange);
        });
        ReportCommand.SetAction(command, error, async (result, token) =>
        {
            var frames = await HeadlessCapture.CollectAsync(
                platform.CreateSource, platform.IdentityPolicy,
                result.GetValue(duration), samplingClock, token);
            var samples = new ActivitySamples(name, frames[0].Full.Timestamp);
            foreach (var frame in frames.Skip(1)) samples.Add(frame);
            var report = ActivityReport.Create(samples, Array.IndexOf(sorts, result.GetValue(sort)),
                result.GetValue(filter)!, result.GetValue(top));
            if (result.GetValue(format) == "json")
                await output.WriteLineAsync(JsonSerializer.Serialize(report.Data, SnapshotReport.JsonOptions));
            else Render(report.Table, output, result.GetValue(noColor));
            return 0;
        });
        return command;
    }

    internal static void Render(TerminalTable report, TextWriter output, bool noColor)
    {
        TerminalTableRenderer.Render(report, output, noColor);
    }
}
