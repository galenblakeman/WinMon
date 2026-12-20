using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [SetCulture("en-US")]
    public void AskAiChartUsesRecordedCpuAcrossProviders([Values] AiProvider provider)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = (window.Preferences with
        {
            Ai = ChartProvider(provider)
        }).WithAiDataMode(AiDataMode.Review);
        var trends = new ResourceTrendArchive();
        var minute = RollingUsageArchive.CompletedMinuteEnd(DateTimeOffset.UtcNow).AddMinutes(-6);
        trends.Add(new MonitorSample(minute.AddSeconds(20), 0, [], 0) { IntervalSeconds = 1 });
        trends.Add(new MonitorSample(minute.AddMinutes(3).AddSeconds(20), 91, [], 0) { IntervalSeconds = 1 });
        using var handler = new ChartReplyHandler(provider, "CPU briefly peaked.\n[[cha", "rt:cpu-history]]\n[[chart:unoffered]]")
            { RequestHistory = provider == AiProvider.Claude };
        using var http = new HttpClient(handler);

        var question = handler.RequestHistory ? "What stands out over the last hour?" : "Show CPU usage over the last hour";
        var pending = window.AskAiAsync(question, new AiClient(http, http), _ => "fixture",
            readBackgroundTrends: _ => Task.FromResult(trends));
        if (window.Preferences.Ai.IsCloud)
        {
            if (handler.RequestHistory)
                Assert.That(handler.Payload, Does.Not.Contain("[[chart:").And.Not.Contain("91.0%"));
            else
                Assert.That(handler.Payload, Is.Null);
            Assert.That(panel.ReadingValues.Text, Does.Contain("91.0%").And.Not.Contain("[[chart:"));
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        FinishWindowCheck(pending);

        Assert.That(handler.Payload, Is.Not.Null, panel.Status.Text);
        Assert.That(handler.Payload, Does.Contain("[[chart:cpu-history]]"));
        var reply = ((AiChatLine[])panel.Transcript.ItemsSource)[^1];
        Assert.That(reply.Text.Trim(), Is.EqualTo("CPU briefly peaked."));
        var chart = reply.Charts!.Single().Chart;
        Assert.That(chart.Points.Select(point => (point.Value, point.StartsSegment)),
            Is.EqualTo(new[] { (0d, true), (91d, true) }));
        Assert.That(reply.WinMonData, Does.Not.Contain("[[chart:"));
    }

    [Test]
    [SetCulture("en-US")]
    public void AskAiChartPlotsBothTemperaturesAcrossProviders([Values] AiProvider provider)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = (window.Preferences with { Ai = ChartProvider(provider) }).WithAiDataMode(AiDataMode.Review);
        var trends = new ResourceTrendArchive();
        var start = RollingUsageArchive.CompletedMinuteEnd(DateTimeOffset.UtcNow).AddMinutes(-6).AddSeconds(20);
        var first = AiTemperatureRangeTests.Sample(start);
        trends.Add(first);
        trends.Add(first with { Timestamp = start.AddMinutes(1) });
        var switched = first with
        {
            Timestamp = start.AddMinutes(2),
            Resources = first.Resources with
            {
                GpuId = "other-gpu", GpuName = "Other GPU", GpuThermals = [new("other-gpu", "Other GPU", 78, null, null, null, null)]
            }
        };
        trends.Add(switched);
        trends.Add(switched with { Timestamp = start.AddMinutes(3) });
        using var handler = new ChartReplyHandler(provider, "Here are the recorded temperatures.\n[[chart:cpu-temperature]]");
        using var http = new HttpClient(handler);

        const string question = "Plot CPU and GPU temperatures over the last hour";
        Assert.That(AiDataIntent.IdentifyRequests(question).Select(request => request.Metric), Is.EqualTo(new[]
            { AiSkillMetric.CpuTemperature, AiSkillMetric.GpuTemperature }));
        var pending = window.AskAiAsync(question, new AiClient(http, http), _ => "fixture",
            readBackgroundTrends: _ => Task.FromResult(trends));
        if (window.Preferences.Ai.IsCloud)
        {
            Assert.That(handler.Payload, Is.Null);
            Assert.That(panel.ReadingValues.Text, Does.Contain("65.0 °C").And.Contain("78.0 °C").And.Not.Contain("[[chart:"));
            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        FinishWindowCheck(pending);

        Assert.That(handler.Payload, Is.Not.Null, panel.Status.Text);
        Assert.That(handler.Payload!.Contains("[[chart:cpu-temperature]]", StringComparison.Ordinal) &&
            handler.Payload.Contains("[[chart:gpu-temperature]]", StringComparison.Ordinal), Is.True, panel.Status.Text);
        var reply = ((AiChatLine[])panel.Transcript.ItemsSource)[^1];
        Assert.That(reply.Charts!.Select(view => view.Chart.Metric), Is.EqualTo(new[]
            { AiChartMetric.CpuTemperature, AiChartMetric.GpuTemperature }));
        var gpu = reply.Charts![1];
        Assert.That(gpu.Chart.Points.Select(point => (point.Value, point.StartsSegment)),
            Is.EqualTo(new[] { (72d, true), (72d, false), (78d, true) }));
        Assert.That(gpu.Chart.Points[^1].Time, Is.EqualTo(RollingUsageArchive.CompletedMinuteEnd(switched.Timestamp.AddMinutes(1))));
        Assert.That(gpu.TopTick, Is.EqualTo("80 °C"));
        Assert.That(gpu.Rows[^1].Description, Does.Contain("Other GPU").And.Contain("78.0 °C"));
    }

    private static AiPreferences ChartProvider(AiProvider provider) => new()
    {
        Enabled = true, Provider = provider, LocalRunner = provider,
        LocalAddress = provider == AiProvider.UnslothDesktop ? "http://localhost:8888" : AiEndpoint.Default(provider),
        LocalModel = "fixture", CloudModel = "fixture", ClaudeModel = "fixture"
    };

    [TestCase(true)]
    [TestCase(false)]
    public void AskAiChartAppUsageFallbackRespectsReview(bool approve)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        var requested = DateTimeOffset.Now.Date.AddDays(-2).AddHours(12);
        var archive = new UsageArchive(TimeZoneInfo.Local);
        archive.Add(new MonitorSample(new DateTimeOffset(requested), 80,
            [new(1, 1, "Worker", 60), new(2, 1, "Editor", 20)], 0)
            { IntervalSeconds = 1, IntervalCpuTicks = 10 * TimeSpan.TicksPerSecond });
        window.DailyUsageArchive = archive;
        using var handler = new ChartReplyHandler(AiProvider.OpenAi, "Worker used the most CPU.");
        using var http = new HttpClient(handler);

        var pending = window.AskAiAsync($"Plot the top apps by CPU time on {requested:yyyy-MM-dd}",
            new AiClient(http, http), _ => "fixture");
        Assert.That(panel.ReadingValues.Text, Does.Contain("Worker").And.Not.Contain("[[chart:"));
        Assert.That(handler.Payload, Is.Null);
        (approve ? panel.ApproveReadings : panel.DeclineReadings).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FinishWindowCheck(pending);

        if (!approve)
        {
            Assert.That(handler.Payload, Is.Null);
            Assert.That(panel.Transcript.ItemsSource, Is.Empty);
            return;
        }
        var reply = ((AiChatLine[])panel.Transcript.ItemsSource)[^1];
        Assert.That(handler.Payload, Does.Contain("[[chart:app-usage]]"));
        var chart = reply.Charts!.Single().Chart;
        Assert.That(chart.Metric, Is.EqualTo(AiChartMetric.AppCpuTime));
        Assert.That(chart.Points.Select(point => (point.Label, point.Value)), Is.EqualTo(new[] { ("Worker", 6d), ("Editor", 2d) }));
    }

    [Test]
    public void AskAiChartHistoryRetainsDataLocallyAndHidesPartialMarkers()
    {
        var chart = new AiReplyChart(AiChartMetric.AppCpuTime, "observed", [new(12, Label: "Worker")]);
        var offers = new Dictionary<string, AiReplyChart> { ["app-usage"] = chart };
        Assert.That(AiChartReply.Parse("Summary\n[[cha", offers, streaming: true).Text, Is.EqualTo("Summary"));
        var parsed = AiChartReply.Parse("Summary\n[[chart:app-usage]]\n[[chart:app-usage]]", offers);
        Assert.That(parsed.Charts, Has.Length.EqualTo(1));
        var reply = new AiMessage("assistant", parsed.Text) { Charts = parsed.Charts };
        var saved = JsonSerializer.Deserialize<AiSavedMessage>(JsonSerializer.Serialize(AiSavedMessage.From(reply)))!.Restore();
        Assert.That(saved.Charts!.Single().Points.Single().Value, Is.EqualTo(12));
        Assert.That(JsonSerializer.Serialize(saved), Does.Not.Contain("Worker"));
        var older = JsonSerializer.Deserialize<AiSavedMessage>("""{"Role":"assistant","Content":"Older reply"}""")!.Restore();
        Assert.That(older.Charts, Is.Null);
    }

    private sealed class ChartReplyHandler(AiProvider provider, params string[] chunks) : HttpMessageHandler
    {
        internal string? Payload { get; private set; }
        internal bool RequestHistory { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var first = Payload is null;
            Payload = await request.Content!.ReadAsStringAsync(cancellationToken);
            string[] toolCall =
            [
                """{"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"history_1","name":"read_winmon_data","input":{"scope":"history","window_minutes":60}}}"""
            ];
            var data = first && RequestHistory ? toolCall : chunks.Select(chunk => provider == AiProvider.Claude
                ? JsonSerializer.Serialize(new { type = "content_block_delta", delta = new { type = "text_delta", text = chunk } })
                : JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = chunk } } } }));
            var end = provider == AiProvider.Claude ? """{"type":"message_stop"}""" : "[DONE]";
            return new(HttpStatusCode.OK) { Content = new StringContent(string.Join("\n\n", data.Append(end)
                .Select(line => $"data: {line}")) + "\n\n") };
        }
    }
}
