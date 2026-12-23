using System.Net;
using System.Net.Http;
using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
public sealed class AiCurrentReadingsTests
{
    [Test]
    public void AnswerMetadataDoesNotHideExplicitHistoryOrUsageRequests()
    {
        const string history = "What were the peak CPU usage, primary disk latency, and memory commit utilization in the last 12 hours? " +
            "Use the same time window for all three and report coverage, missing time, peak times, and units.";
        const string usage = "Which five apps used the most CPU in the last 12 hours? " +
            "Include the resolved time range, recorded coverage, missing time, and whether apps that have exited are included.";

        Assert.Multiple(() =>
        {
            Assert.That(AiDataIntent.IdentifyRequests(AiDataIntent.DirectRoutingQuestion(history)), Is.EqualTo(new[]
            {
                new AiSkillRequest(AiDataSources.History, AiSkillMetric.Cpu, HistoryMinutes: 720),
                new AiSkillRequest(AiDataSources.History, AiSkillMetric.DiskLatency, HistoryMinutes: 720),
                new AiSkillRequest(AiDataSources.History, AiSkillMetric.Commit, HistoryMinutes: 720)
            }));
            Assert.That(AiDataIntent.IdentifyRequests(AiDataIntent.DirectRoutingQuestion(usage)), Is.EqualTo(new[]
            {
                new AiSkillRequest(AiDataSources.AppUsage, AiSkillMetric.Cpu, AiUsagePeriod.Last12Hours)
            }));
        });
    }

    [TestCase("Give current CPU, physical memory, GPU and disk activity for C and D.", true)]
    [TestCase("What is my current system-wide CPU utilization?", true)]
    [TestCase("What is Worker.exe using right now?", false)]
    [TestCase("What happened at the same time as that peak?", false)]
    [TestCase("Compare current CPU with the historical peak.", false)]
    public void ExplicitCurrentSystemScopeOverridesInheritedProcessOrHistoryScope(string question, bool expected) =>
        Assert.That(AiDataIntent.IsExplicitCurrentSystemRequest(question), Is.EqualTo(expected));

    [TestCase("Find the running WinMon.exe process. Return JSON with pid and totalPhysicalGiB.")]
    [TestCase("Locate Worker.exe and report its CPU plus system-wide CPU.")]
    [TestCase("Identify Editor.exe and compare process memory with system available RAM.")]
    public void CompoundProcessAndSystemQuestionsDeterministicallyReadBothDomains(string question)
    {
        var requests = AiCompoundRequest.Identify(question);
        Assert.That(requests.Select(request => request.Sources),
            Is.EqualTo(new[] { AiDataSources.ProcessDetails, AiDataSources.CurrentReadings }));
        Assert.That(requests[0].Application, Does.EndWith(".exe"));
    }

    [TestCase("2026-12-17", true)]
    [TestCase("2026-02-30", false)]
    public void AppUsageToolAcceptsOnlyAValidIsoDate(string input, bool valid)
    {
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new
            {
                type = "tool_use", id = "usage", name = "read_winmon_data",
                input = new { scope = "app_usage", application = "csc", usage_date = input }
            }
        }));
        var tool = new AiDataTool(AiDataSources.AppUsage);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        if (valid)
        {
            var request = tool.Complete().Single().Request;
            Assert.That(request.UsageDate, Is.EqualTo(new DateOnly(2026, 12, 17)));
            Assert.That(AiQuestionRange.Resolve(request, "How much CPU did csc use on 12/17/2026?",
                DateTimeOffset.UtcNow, TimeZoneInfo.Utc)?.UsageDate, Is.EqualTo(request.UsageDate));
        }
        else
        {
            Assert.That(tool.Complete().Single().Rejection, Is.Not.Null);
        }
    }

    [Test]
    public void CompoundQuestionRoutesBothCrashesAndHealth()
    {
        var requests = AiDataIntent.IdentifyRequests("Which apps have been crashing, and is the disk slow or the CPU hot?");
        Assert.That(requests.Select(request => request.Sources),
            Is.EqualTo(new[] { AiDataSources.AppCrashes, AiDataSources.SystemHealth }));
    }

    [Test]
    public void ClaudeContinuationPairsAllToolResultsWithTheirOriginalCalls()
    {
        var tool = new AiDataTool(AiDataSources.AppCrashes | AiDataSources.SystemHealth);
        using var first = JsonDocument.Parse("""
            {"index":1,"content_block":{"type":"tool_use","id":"crashes","name":"read_winmon_data","input":{}}}
            """);
        using var second = JsonDocument.Parse("""
            {"index":2,"content_block":{"type":"tool_use","id":"health","name":"read_winmon_data","input":{"scope":"system_health"}}}
            """);
        using var delta = JsonDocument.Parse("""
            {"index":1,"delta":{"type":"input_json_delta","partial_json":"{\"scope\":\"app_crashes\"}"}}
            """);
        tool.ObserveClaude(first.RootElement, "content_block_start");
        tool.ObserveClaude(second.RootElement, "content_block_start");
        tool.ObserveClaude(delta.RootElement, "content_block_delta");
        var calls = tool.Complete();
        Assert.That(calls.Select(call => call.Request.Sources),
            Is.EqualTo(new[] { AiDataSources.AppCrashes, AiDataSources.SystemHealth }));

        var wire = JsonSerializer.SerializeToElement(AiDataTool.RequestBody(
            new AiPreferences { Provider = AiProvider.Claude, ClaudeModel = "fixture" }, [new("user", "Compare")],
            AiDataSources.None, [new([new(calls[0], "Crash evidence"), new(calls[1], "Health evidence")])]));
        var messages = wire.GetProperty("messages");
        var uses = messages[1].GetProperty("content");
        var results = messages[2].GetProperty("content");
        Assert.That(uses.EnumerateArray().Select(use => use.GetProperty("id").GetString()),
            Is.EqualTo(new[] { "crashes", "health" }));
        Assert.That(uses.EnumerateArray().Select(use => use.GetProperty("input").GetProperty("scope").GetString()),
            Is.EqualTo(new[] { "app_crashes", "system_health" }));
        Assert.That(results.EnumerateArray().SkipLast(1).Select(result => result.GetProperty("tool_use_id").GetString()),
            Is.EqualTo(new[] { "crashes", "health" }));
        Assert.That(results.EnumerateArray().SkipLast(1).Select(result => result.GetProperty("content").GetString()),
            Is.EqualTo(new[] { "Crash evidence", "Health evidence" }));
        Assert.That(wire.GetProperty("tool_choice").GetProperty("type").GetString(), Is.EqualTo("none"));
    }

    [Test]
    public void ContinuationsPreserveScopeSpecificInputs()
    {
        var exchanges = new AiDataExchange[]
        {
            new(new("point", new(AiDataSources.History, HistoryTime: "12:34")), "Point"),
            new(new("rolling", new(AiDataSources.History, AiSkillMetric.Memory, HistoryMinutes: 30)), "Rolling"),
            new(new("usage", new(AiDataSources.AppUsage, Period: AiUsagePeriod.Today, Application: "editor.exe")), "Usage"),
            new(new("live", new(AiDataSources.LivePerformance, AiSkillMetric.Io)), "Live")
        };
        var wire = JsonSerializer.SerializeToElement(AiDataTool.RequestBody(
            new AiPreferences { Provider = AiProvider.OpenAi }, [new("user", "Compare")], AiDataSources.None, [new(exchanges)]));
        var inputs = wire.GetProperty("messages")[2].GetProperty("tool_calls").EnumerateArray()
            .Select(item => item.GetProperty("function").GetProperty("arguments").GetString());

        Assert.That(inputs, Is.EqualTo(new[]
        {
            """{"scope":"history","local_time":"12:34"}""",
            """{"scope":"history","window_minutes":30,"metric":"memory"}""",
            """{"scope":"app_usage","metric":"cpu","usage_period":"today","application":"editor.exe"}""",
            """{"scope":"live_performance","metric":"io","usage_period":"session"}"""
        }));
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 17, 18, 0, 0, TimeSpan.Zero);

    [Test]
    public void LiveSkillRanksFreshDesktopProcessesAndOmitsPrivateFields()
    {
        var processes = Enumerable.Range(1, 7).Select(index => new ProcessUsage(index, 1, $"Process-{index}", index)
            { ImagePath = @"C:\Private\Path.exe" }).ToArray();
        var sample = MakeSample(Now, processes);
        var snapshot = AiSkillData.LivePerformance(sample, Now, true, AiSkillMetric.Cpu)!;
        Assert.That(snapshot, Does.StartWith(Strings.AiLivePerformance).And.Contain(Strings.AiReadingsWhilePaused)
            .And.Contain("Process-7").And.Not.Contain("Process-1").And.Not.Contain(@"C:\Private"));
        Assert.That(snapshot.IndexOf("Process-7", StringComparison.Ordinal),
            Is.LessThan(snapshot.IndexOf("Process-6", StringComparison.Ordinal)));
        Assert.That(AiSkillData.LivePerformance(sample, Now.AddSeconds(4), false, AiSkillMetric.Cpu), Is.Null);
    }

    [Test]
    public void AppUsageSeparatesRecordedCalendarDaysFromTheCurrentSession()
    {
        var ledger = new UsageLedger(Now.AddMinutes(-1));
        ledger.Add(MakeSample(Now, new ProcessUsage(1, 1, "Session app", 60)
            { ImagePath = @"C:\Private\Session.exe" }));
        var archive = new UsageArchive(TimeZoneInfo.Utc);
        archive.Add(MakeSample(Now.AddDays(-1), new ProcessUsage(2, 1, "Yesterday app", 80)));

        var session = AiSkillData.AppUsage(ledger, Now, archive, Now, AiSkillMetric.Cpu, AiUsagePeriod.Session);
        var yesterday = AiSkillData.AppUsage(ledger, Now, archive, Now, AiSkillMetric.Cpu, AiUsagePeriod.Yesterday);
        Assert.That(session, Does.Contain("Session app").And.Not.Contain("Yesterday app").And.Not.Contain(@"C:\Private"));
        Assert.That(yesterday, Does.Contain("Yesterday app").And.Not.Contain("Session app"));
        Assert.That(AiSkillData.AppUsage(ledger, Now, archive, Now, AiSkillMetric.Cpu, AiUsagePeriod.Today), Is.Null);
    }

    [Test]
    public void ThirtyDayUsageIncludesOlderRecordedDays()
    {
        var archive = new UsageArchive(TimeZoneInfo.Utc);
        archive.Add(MakeSample(Now.AddDays(-20), new ProcessUsage(2, 1, "Older app", 80)));
        archive.Add(MakeSample(Now.AddDays(-40), new ProcessUsage(3, 1, "Expired app", 80)));
        var ledger = new UsageLedger(Now);

        Assert.That(AiSkillData.AppUsage(ledger, Now, archive, Now, AiSkillMetric.Cpu, AiUsagePeriod.LastSevenDays), Is.Null);
        Assert.That(AiSkillData.AppUsage(ledger, Now, archive, Now, AiSkillMetric.Cpu, AiUsagePeriod.LastThirtyDays),
            Does.Contain("Older app").And.Not.Contain("Expired app"));
    }

    private static MonitorSample MakeSample(DateTimeOffset at, params ProcessUsage[] processes) =>
        new(at, 80, processes, 0) { IntervalSeconds = 1, IntervalCpuTicks = TimeSpan.TicksPerSecond * 10 };

    [Test]
    public void LastDayUsageIncludesOnlyCompleteIntervalsInsideTheRollingWindow()
    {
        var history = new UsageHistory(capacity: 90_000);
        var start = Now.AddHours(-24);
        history.Add(MakeSample(start, new ProcessUsage(1, 1, "EndsAtCutoff", 90)));
        history.Add(MakeSample(start.AddMilliseconds(500), new ProcessUsage(2, 1, "CrossesCutoff", 90)));
        history.Add(MakeSample(start.AddSeconds(1), new ProcessUsage(3, 1, "StartsAtCutoff", 5)));
        history.Add(MakeSample(Now, new ProcessUsage(4, 1, "EndsAtRequest", 8)));
        history.Add(MakeSample(Now.AddSeconds(1), new ProcessUsage(5, 1, "AfterRequest", 90)));

        var snapshot = AiSkillData.RecentAppUsage(history, Now, AiSkillMetric.Cpu);
        Assert.That(snapshot, Does.Contain("StartsAtCutoff").And.Contain("EndsAtRequest")
            .And.Contain(Strings.UsagePeriodPartial)
            .And.Contain(Strings.Format(Strings.AiHistoryWindow, AiSkillData.Timestamp(start), AiSkillData.Timestamp(Now)))
            .And.Not.Contain("EndsAtCutoff").And.Not.Contain("CrossesCutoff").And.Not.Contain("AfterRequest"));
    }

    [TestCase("How busy is my PC right now?", (int)AiDataSources.LivePerformance, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("What percent of my CPU is in use right now?", (int)AiDataSources.LivePerformance, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("What’s using the most CPU right now?", (int)AiDataSources.LivePerformance, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("What’s using the most memory right now?", (int)AiDataSources.LivePerformance, (int)AiSkillMetric.Memory, (int)AiUsagePeriod.Session)]
    [TestCase("Which processes are using the most memory?", (int)AiDataSources.LivePerformance, (int)AiSkillMetric.Memory, (int)AiUsagePeriod.Session)]
    [TestCase("Show top processes by CPU.", (int)AiDataSources.LivePerformance, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("Is there any services I should disable?", (int)AiDataSources.ServiceUsage, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("Which Windows services can I stop?", (int)AiDataSources.ServiceUsage, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("Disable the Windows Update service.", (int)AiDataSources.None, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("Tell me about my processes usage?", (int)AiDataSources.LivePerformance, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("Show my processes’ memory usage.", (int)AiDataSources.LivePerformance, (int)AiSkillMetric.Memory, (int)AiUsagePeriod.Session)]
    [TestCase("Show process usage by CPU time today.", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Today)]
    [TestCase("What is process usage?", (int)AiDataSources.None, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("Show live performance and app usage.", (int)AiDataSources.Both, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("What apps have been using my computer the most?", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("Which apps used the most CPU today?", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Today)]
    [TestCase("Give me top 5 apps over last day", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Last24Hours)]
    [TestCase("Which apps used the most CPU in the last twelve hours?", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Last12Hours)]
    [TestCase("What as top cpu user over last 12 hours?", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Last12Hours)]
    [TestCase("Show the top 5 apps over the last 24 hours.", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Last24Hours)]
    [TestCase("Give me the top 5 apps by disk I/O for the previous calendar day.", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Io, (int)AiUsagePeriod.Yesterday)]
    [TestCase("Which apps used the most disk I/O this week?", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Io, (int)AiUsagePeriod.ThisWeek)]
    [TestCase("Which apps used the most GPU yesterday?", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Gpu, (int)AiUsagePeriod.Yesterday)]
    [TestCase("Show app usage for the last seven days.", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.LastSevenDays)]
    [TestCase("Show app usage for the past 30 days.", (int)AiDataSources.AppUsage, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.LastThirtyDays)]
    [TestCase("What does a CPU do?", (int)AiDataSources.None, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("What can you tell me about my computer hardware?", (int)AiDataSources.HardwareInfo, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("What GPU do I have?", (int)AiDataSources.HardwareInfo, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("How much RAM is installed?", (int)AiDataSources.HardwareInfo, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("What is computer hardware?", (int)AiDataSources.None, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    [TestCase("Summarize the current tab.", (int)AiDataSources.None, (int)AiSkillMetric.Cpu, (int)AiUsagePeriod.Session)]
    public void DirectQuestionsSelectTheNamedSkillAndScope(string question, int sources, int metric, int period) =>
        Assert.That(AiDataIntent.Identify(question), Is.EqualTo(
            new AiSkillRequest((AiDataSources)sources, (AiSkillMetric)metric, (AiUsagePeriod)period)));

    [Test]
    public void SnapshotPreservesPartialReadingsAndRejectsStaleOrEmptySamples()
    {
        var sample = new MonitorSample(Now.AddSeconds(-1), null, [], 0, IsGap: true)
        {
            Resources = new ResourceSample
            {
                UsedMemoryBytes = 2UL << 30, TotalMemoryBytes = 8UL << 30,
                DiskName = "C:", DiskActivePercent = double.NaN, DiskReadBytesPerSecond = 1 << 20,
                DiskWriteBytesPerSecond = 2 << 20,
                SecondaryDiskName = "D:", SecondaryDiskActivePercent = 0,
                SecondaryDiskReadBytesPerSecond = 0, SecondaryDiskWriteBytesPerSecond = 3 << 20,
                NetworkName = "Private SSID", ReceiveBytesPerSecond = 1024,
                SendBytesPerSecond = -1, GpuId = "gpu-1", GpuName = "Fixture GPU", GpuEngine = "3D", GpuPercent = 0
            }
        };

        var snapshot = AiCurrentReadings.Capture(sample, Now, true)!;
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.ObservedAt, Is.EqualTo(sample.Timestamp));
            Assert.That(snapshot.ViewPaused, Is.True);
            Assert.That(snapshot.CpuPercent, Is.Null);
            Assert.That(snapshot.DiskActivePercent, Is.Null);
            Assert.That(snapshot.ReceiveBytesPerSecond, Is.EqualTo(1024));
            Assert.That(snapshot.SendBytesPerSecond, Is.Null);
            Assert.That(snapshot.GpuPercent, Is.Zero);
            Assert.That(snapshot.Disks.Select(disk => disk.Name), Is.EqualTo(new[] { "C:", "D:" }));
            Assert.That(snapshot.Disks[1].ActivePercent, Is.Zero);
            Assert.That(snapshot.ToDisplayText(), Does.Contain("2 GiB / 8 GiB")
                .And.Contain("C: · Active Unavailable · Read 1 MiB/s · Write 2 MiB/s · Total 3 MiB/s")
                .And.Contain("D: · Active 0% · Read 0 MiB/s · Write 3 MiB/s · Total 3 MiB/s")
                .And.Contain("Fixture GPU · 0% · 3D").And.Not.Contain("Private SSID"));
            Assert.That(AiCurrentReadings.Capture(sample, Now.AddSeconds(3), false), Is.Null);
            Assert.That(AiCurrentReadings.Capture(sample with { Resources = new() }, Now, false), Is.Null);
            Assert.That(AiCurrentReadings.Capture(null, Now, false), Is.Null);
        });
    }

    [TestCase(AiProvider.Ollama)]
    [TestCase(AiProvider.OpenAi)]
    [TestCase(AiProvider.Claude)]
    public async Task ToolRequestCarriesNoSnapshotUntilExchangeIsSupplied(AiProvider provider)
    {
        const string readings = "Current CPU 57.1%";
        var claude = provider == AiProvider.Claude;
        using var handler = new ReadingHandler(claude);
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        var settings = new AiPreferences
        {
            Provider = provider, LocalModel = "test", CloudModel = "test", ClaudeModel = "test"
        };
        AiMessage[] turn = [new("user", "How busy is my PC?")];
        AiDataCall? call = null;
        await foreach (var update in client.ChatAsync(settings, "fake-key", turn, AiDataSources.Both, null, CancellationToken.None))
            if (update.DataCall is { } requested) call = requested;

        Assert.That(call! with { ClaudeTurn = null }, Is.EqualTo(new AiDataCall("call_1",
            new AiSkillRequest(AiDataSources.Both, AiSkillMetric.Io, AiUsagePeriod.Today))));
        Assert.That(handler.Bodies.Single(),
            Does.Contain("read_winmon_data").And.Contain("live_performance").And.Contain("app_usage").And.Not.Contain(readings));

        var answer = new List<string?>();
        await foreach (var update in client.ChatAsync(settings, "fake-key", turn, AiDataSources.None,
                           [new AiDataRound([new(call!, readings)])], CancellationToken.None))
            answer.Add(update.Text);
        using var sent = JsonDocument.Parse(handler.Bodies[1]);
        var messages = sent.RootElement.GetProperty("messages");
        var last = messages[messages.GetArrayLength() - 1];
        var result = claude ? last.GetProperty("content")[0] : last;
        Assert.Multiple(() =>
        {
            Assert.That(answer, Is.EqualTo(new[] { "Current CPU is 57.1%." }));
            Assert.That(result.GetProperty(claude ? "tool_use_id" : "tool_call_id").GetString(), Is.EqualTo(call!.Id));
            Assert.That(result.GetProperty("content").GetString(), Is.EqualTo(readings));
            Assert.That(claude ? sent.RootElement.GetProperty("tool_choice").GetProperty("type").GetString() :
                sent.RootElement.TryGetProperty("tools", out _) ? "offered" : "none", Is.EqualTo("none"));
        });
    }

    [Test]
    public async Task ClaudeContinuationReplaysItsThinkingAfterAnUnchangedPrompt()
    {
        using var handler = new ReadingHandler(claude: true, thinking: true);
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        var settings = new AiPreferences { Provider = AiProvider.Claude, ClaudeModel = "test" };
        AiMessage[] turn = [new("user", "How busy is my PC?")];
        AiDataCall? call = null;
        await foreach (var update in client.ChatAsync(settings, "fake-key", turn,
                           AiDataSources.Both | AiDataSources.History | AiDataSources.CurrentReadings, null, CancellationToken.None))
            call = update.DataCall ?? call;
        await foreach (var _ in client.ChatAsync(settings, "fake-key", turn, AiDataSources.None,
                           [new AiDataRound([new(call!, "CPU 57.1%")], "Chart guidance")], CancellationToken.None)) { }

        using var first = JsonDocument.Parse(handler.Bodies[0]);
        using var second = JsonDocument.Parse(handler.Bodies[1]);
        foreach (var unchanged in new[] { "system", "tools", "max_tokens" })
            Assert.That(second.RootElement.GetProperty(unchanged).GetRawText(),
                Is.EqualTo(first.RootElement.GetProperty(unchanged).GetRawText()), unchanged);
        Assert.That(first.RootElement.GetProperty("max_tokens").GetInt32(), Is.GreaterThanOrEqualTo(16_000));
        var messages = second.RootElement.GetProperty("messages");
        Assert.That(messages[0].GetRawText(), Is.EqualTo(first.RootElement.GetProperty("messages")[0].GetRawText()));
        using var expected = JsonDocument.Parse("""
            [{"type":"thinking","thinking":"Check load","signature":"sig+/="},
             {"type":"redacted_thinking","data":"opaque"},
             {"type":"tool_use","id":"call_1","name":"read_winmon_data","input":{"scope":"both","metric":"io","usage_period":"today"}}]
            """);
        Assert.That(JsonElement.DeepEquals(messages[1].GetProperty("content"), expected.RootElement), Is.True,
            messages[1].GetRawText());
        var results = messages[2].GetProperty("content");
        Assert.That(results[0].GetProperty("type").GetString(), Is.EqualTo("tool_result"));
        Assert.That(results[1].GetProperty("text").GetString(),
            Does.Contain(AiDataTool.AnswerGuidance(AiDataSources.Both)).And.Contain("Chart guidance"));
    }

    [Test]
    public void RejectsUsageWhenOnlyLivePerformanceWasOffered()
    {
        using var json = JsonDocument.Parse("""
            {"tool_calls":[{"index":0,"id":"call_1","function":{"name":"read_winmon_data","arguments":"{\"scope\":\"app_usage\"}"}}]}
            """);
        var tool = new AiDataTool(AiDataSources.LivePerformance);
        tool.ObserveCompletion(json.RootElement);
        Assert.That(tool.Complete().Single().Rejection, Is.Not.Null);
    }

    [Test]
    public void HardwareSnapshotOmitsIdentifiersAndKeepsPartialInventory()
    {
        var inventory = new HardwareInventorySnapshot(1, Now, Now, "partial", true, false,
            new("ok", false, [], new(["Example CPU"], 8, 16, [])),
            new("ok", false, [], new([new("Example Board", "Model B", "1", "private serial")])),
            new("ok", false, [], new(32UL << 30, null, null, null, [])),
            new("unavailable", false, [], null),
            new("ok", false, [], new([new(0, "Example SSD", null, 512UL << 30, 4, 17, null, ["C:"])])),
            new("ok", false, [], new([new("C:\\", "private volume label", "NTFS", null, null, true, false)])),
            new("ok", false, [], new([new("private adapter alias", "Example Ethernet", null, null, null,
                null, null, null)])));

        Assert.That(AiHardwareSkill.Format(inventory), Does.Contain("Example CPU").And.Contain("Example Board")
            .And.Contain("32 GiB").And.Contain("Example SSD").And.Contain("Example Ethernet")
            .And.Contain(Strings.HardwarePartialInformation).And.Not.Contain("private").And.Not.Contain("C:"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void HardwareToolCallRequiresHardwareScopeToBeOffered(bool offered)
    {
        using var json = JsonDocument.Parse("""
            {"tool_calls":[{"index":0,"id":"hardware_1","function":{"name":"read_winmon_data","arguments":"{\"scope\":\"hardware_info\"}"}}]}
            """);
        var tool = new AiDataTool(offered ? AiDataSources.Both | AiDataSources.HardwareInfo : AiDataSources.Both);
        tool.ObserveCompletion(json.RootElement);
        if (offered)
            Assert.That(tool.Complete().Single(), Is.EqualTo(new AiDataCall("hardware_1", new(AiDataSources.HardwareInfo))));
        else
            Assert.That(tool.Complete().Single().Rejection, Is.Not.Null);
    }

    private sealed class ReadingHandler(bool claude, bool thinking = false) : HttpMessageHandler
    {
        internal List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(token));
            var stream = (claude, Bodies.Count == 1) switch
            {
                (true, true) when thinking => """
                    data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}
                    data: {"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"Check "}}
                    data: {"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"load"}}
                    data: {"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"sig+/="}}
                    data: {"type":"content_block_start","index":1,"content_block":{"type":"redacted_thinking","data":"opaque"}}
                    data: {"type":"content_block_start","index":2,"content_block":{"type":"text","text":""}}
                    data: {"type":"content_block_start","index":3,"content_block":{"type":"tool_use","id":"call_1","name":"read_winmon_data","input":{}}}
                    data: {"type":"content_block_delta","index":3,"delta":{"type":"input_json_delta","partial_json":"{\"scope\":\"both\",\"metric\":\"io\","}}
                    data: {"type":"content_block_delta","index":3,"delta":{"type":"input_json_delta","partial_json":"\"usage_period\":\"today\"}"}}
                    data: {"type":"message_delta","delta":{"stop_reason":"tool_use"}}
                    data: {"type":"message_stop"}
                    """,
                (true, true) => """
                    data: {"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"call_1","name":"read_winmon_data","input":{}}}
                    data: {"type":"content_block_delta","index":0,"delta":{"type":"input_json_delta","partial_json":"{\"scope\":\"both\",\"metric\":\"io\",\"usage_period\":\"today\"}"}}
                    data: {"type":"message_stop"}
                    """,
                (false, true) => """
                    data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_1","function":{"name":"read_winmon_"}}]}}]}
                    data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"name":"data","arguments":"{\"scope\":\"both\",\"metric\":\"io\",\"usage_period\":\"today\"}"}}]}}]}
                    data: [DONE]
                    """,
                (true, false) => """
                    data: {"type":"content_block_delta","delta":{"type":"text_delta","text":"Current CPU is 57.1%."}}
                    data: {"type":"message_stop"}
                    """,
                _ => """
                    data: {"choices":[{"delta":{"content":"Current CPU is 57.1%."}}]}
                    data: [DONE]
                    """
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(stream) };
        }
    }
}
