using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiCapacitySkillsTests
{
    [TestCase("Show live memory pressure?", (int)AiDataSources.MemoryPressure)]
    [TestCase("How much VRAM am I using?", (int)AiDataSources.GpuMemory)]
    public void RoutesClearLiveQuestionsAndRejectsHistoricalToolRequests(string question, int scope)
    {
        var request = AiDataIntent.IdentifyRequests(question).Single();
        Assert.That(request.Sources, Is.EqualTo((AiDataSources)scope));
        Assert.That(AiQuestionRange.Resolve(request, question, DateTimeOffset.UtcNow, TimeZoneInfo.Utc), Is.Not.Null);
        Assert.That(AiQuestionRange.Resolve(request, "What was it yesterday?", DateTimeOffset.UtcNow, TimeZoneInfo.Utc), Is.Null);
    }

    [Test]
    public void MemorySnapshotsKeepMissingReadingsExplicitAndRequireFreshSamples()
    {
        var now = DateTimeOffset.UtcNow;
        var sample = new MonitorSample(now.AddSeconds(-1), 2, [], 0)
        {
            Resources = new ResourceSample { AvailableMemoryBytes = 0, GpuSharedMemoryUsedBytes = 0 }
        };
        var ram = AiMemoryReadings.Capture(AiDataSources.MemoryPressure, sample, now, false);
        var vram = AiMemoryReadings.Capture(AiDataSources.GpuMemory, sample, now, false);
        Assert.That(ram, Does.Contain($"{Strings.DetailAvailable} · {UsageText.Bytes(0)}")
            .And.Contain($"{Strings.DetailPagingReads} · {Strings.Unavailable}"));
        Assert.That(vram, Does.Contain($"{Strings.DetailSharedMemory} · {UsageText.Bytes(0)}")
            .And.Contain($"{Strings.DetailDedicatedMemory} · {Strings.Unavailable} / {Strings.Unavailable}"));
        Assert.That(vram, Does.Not.Contain(Strings.ProcessesTab));
        var ranked = AiMemoryReadings.Capture(AiDataSources.GpuMemory, sample with
        {
            Processes =
            [
                new ProcessUsage(1, 1, "small", 1) { GpuMemoryBytes = 1024 }, new ProcessUsage(2, 2, "none", 1),
                new ProcessUsage(3, 3, "large", 1) { GpuMemoryBytes = 4096 }
            ]
        }, now, false)!;
        Assert.That(ranked.Split('\n')[^2..], Is.EqualTo(new[]
        {
            $"large · {Strings.GpuMemory}: {UsageText.Bytes(4096)}", $"small · {Strings.GpuMemory}: {UsageText.Bytes(1024)}"
        }));
        Assert.That(AiMemoryReadings.Capture(AiDataSources.GpuMemory, sample, now.AddSeconds(4), false), Is.Null);
        Assert.That(AiMemoryReadings.Capture(AiDataSources.MemoryPressure, sample with { IsGap = true }, now, false), Is.Null);
    }
}

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void AskAiCapacitySkillsPreviewTheThreeToolResultsBeforeCloudSharing()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var panel = OpenApprovalPanel(ui.Window);
        using var handler = new CapacityToolHandler();
        using var http = new HttpClient(handler);
        var previewOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var visibility = DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(Border));
        EventHandler observe = (_, _) =>
        {
            if (panel.ReadingPreview.Visibility == Visibility.Visible) previewOpened.TrySetResult();
        };
        visibility.AddValueChanged(panel.ReadingPreview, observe);
        try
        {
            var pending = ui.Window.AskAi.AskAiAsync("Can you assess whether I have room for my workload?",
                new AiClient(http, http), _ => "fixture-key",
                () => new MonitorSample(DateTimeOffset.UtcNow, 20, [], 0)
                {
                    Resources = new ResourceSample
                    {
                        AvailableMemoryBytes = 2UL << 30, CommittedBytes = 15UL << 30, CommitLimitBytes = 20UL << 30,
                        PagingReadsPerSecond = 11.5, GpuName = "Capacity GPU", GpuEngine = "3D",
                        GpuMemoryUsedBytes = 6UL << 30, GpuMemoryTotalBytes = 8UL << 30,
                        GpuSharedMemoryUsedBytes = 1UL << 30
                    }
                },
                readDiskCapacity: _ => [new("R:", 100L << 30, 3L << 30)]);
            TestDispatcher.Run(() => Task.WhenAny(previewOpened.Task, pending));
            Assert.That(panel.ReadingPreview.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(handler.Payloads, Has.Count.EqualTo(1));
            using var first = JsonDocument.Parse(handler.Payloads[0]);
            var scopes = first.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("parameters")
                .GetProperty("properties").GetProperty("scope").GetProperty("enum");
            Assert.That(scopes.EnumerateArray().Select(scope => scope.GetString()), Is.SupersetOf(CapacityToolHandler.Scopes));
            var preview = panel.ReadingValues.Text;
            Assert.That(preview, Does.Contain("R:").And.Contain(UsageText.Bytes(3L << 30))
                .And.Contain(Strings.Format(Strings.PercentOneDecimal, 75))
                .And.Contain("11.5").And.Contain("Capacity GPU").And.Contain(UsageText.Bytes(6L << 30)));

            panel.ApproveReadings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestDispatcher.Run(() => pending);
            using var second = JsonDocument.Parse(handler.Payloads[1]);
            var messages = second.RootElement.GetProperty("messages").EnumerateArray().ToArray();
            var calls = messages.Single(message => message.TryGetProperty("tool_calls", out _)).GetProperty("tool_calls");
            Assert.That(calls.EnumerateArray().Select(call => call.GetProperty("function").GetProperty("arguments").GetString()),
                Is.EqualTo(CapacityToolHandler.Scopes.Select(scope => JsonSerializer.Serialize(new { scope }))));
            var reply = panel.Lines[^1];
            Assert.That(reply.WinMonData, Is.EqualTo(preview));
        }
        finally
        {
            visibility.RemoveValueChanged(panel.ReadingPreview, observe);
        }
    }

    private sealed class CapacityToolHandler : HttpMessageHandler
    {
        internal static readonly string[] Scopes = ["disk_capacity", "memory_pressure", "gpu_memory"];
        internal List<string> Payloads { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Payloads.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            var calls = Scopes.Select((scope, index) => new
            {
                index, id = scope, function = new { name = "read_winmon_data", arguments = JsonSerializer.Serialize(new { scope }) }
            }).ToArray();
            var update = Payloads.Count == 1
                ? JsonSerializer.Serialize(new { choices = new[] { new { delta = new { tool_calls = calls } } } })
                : """{"choices":[{"delta":{"content":"Here are the current readings."}}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"data: {update}\n\ndata: [DONE]") };
        }
    }
}
