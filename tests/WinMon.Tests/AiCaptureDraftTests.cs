using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiCaptureDraftTests
{
    [TestCase(AiProvider.Claude)]
    [TestCase(AiProvider.OpenAi)]
    public void DraftRequestAdvertisesOnlyTheBoundedDraftTool(AiProvider provider)
    {
        var body = JsonSerializer.SerializeToElement(AiDataTool.RequestBody(
            new AiPreferences { Provider = provider }, [new("user", "Draft a rule")], AiDataSources.None, null,
            CaptureMetric.PrimaryDiskLatency));
        var tool = body.GetProperty("tools").EnumerateArray().Single();
        var definition = provider == AiProvider.Claude ? tool : tool.GetProperty("function");
        var schema = definition.GetProperty(provider == AiProvider.Claude ? "input_schema" : "parameters");

        Assert.That(definition.GetProperty("name").GetString(), Is.EqualTo("draft_capture_rule"));
        Assert.That(schema.GetProperty("additionalProperties").GetBoolean(), Is.False);
        Assert.That(schema.GetProperty("required").EnumerateArray().Select(item => item.GetString()),
            Is.EqualTo(new[] { "threshold", "duration_seconds" }));
        Assert.That(schema.GetProperty("properties").GetProperty("threshold").GetProperty("maximum").GetDouble(),
            Is.EqualTo(60_000));
    }

    [Test]
    public void DraftCallRejectsReusedIdsAndASecondIndependentCall()
    {
        using var first = JsonDocument.Parse("""
            {"index":0,"content_block":{"type":"tool_use","id":"draft","name":"draft_capture_rule",
            "input":{"threshold":85,"duration_seconds":10}}}
            """);
        using var duplicate = JsonDocument.Parse("""
            {"index":1,"content_block":{"type":"tool_use","id":"draft","name":"draft_capture_rule"}}
            """);
        using var second = JsonDocument.Parse("""
            {"index":1,"content_block":{"type":"tool_use","id":"next","name":"draft_capture_rule"}}
            """);
        var tool = new AiDataTool(AiDataSources.None, draftMetric: CaptureMetric.Cpu);
        tool.ObserveClaude(first.RootElement, "content_block_start");

        Assert.Throws<AiException>(() => tool.ObserveClaude(duplicate.RootElement, "content_block_start"));
        Assert.Throws<AiException>(() => tool.ObserveClaude(second.RootElement, "content_block_start"));
        Assert.That(tool.Complete().Single().CaptureDraft, Is.EqualTo(new AiCaptureDraft(CaptureMetric.Cpu, 85, 10)));
    }

    [TestCase("Capture an incident when CPU stays above 90% for 30 seconds", CaptureMetric.Cpu, 90, 30)]
    [TestCase("set auto capture rule for CPU > 95% for 30 sec", CaptureMetric.Cpu, 95, 30)]
    [TestCase("Capture when your CPU stays above 90% for 30 seconds", CaptureMetric.Cpu, 90, 30)]
    [TestCase("Capture an incident when CPU temperature exceeds 85°C for 20 seconds", CaptureMetric.CpuTemperature, 85, 20)]
    [TestCase("Capture an incident when GPU temperature exceeds 82°C for 15 seconds", CaptureMetric.GpuTemperature, 82, 15)]
    [TestCase("Capture when memory pressure stays above 94% for 20 seconds", CaptureMetric.CommitUtilizationPercent, 94, 20)]
    [TestCase("Capture when commit utilization goes above 93 percent for 10 seconds", CaptureMetric.CommitUtilizationPercent, 93, 10)]
    [TestCase("Capture when paging reads exceed 150 reads/s for 10 seconds", CaptureMetric.PagingReadsPerSecond, 150, 10)]
    [TestCase("Set a capture rule for primary-disk latency > 42.5 ms for 10 sec", CaptureMetric.PrimaryDiskLatency, 42.5, 10)]
    public void RecognizesExplicitDraftIntentAndCondition(string prompt, CaptureMetric metric, double threshold, int seconds)
    {
        Assert.That(AiCaptureDraft.IsRequest(prompt), Is.True);
        Assert.That(AiCaptureDraft.ScopeFromPrompt(prompt)?.Metric, Is.EqualTo(metric));
        Assert.That(AiCaptureDraft.FromPrompt(prompt, metric), Is.EqualTo(new AiCaptureDraft(metric, threshold, seconds)));
        Assert.That(AiCaptureDraft.IsRequest("Why did my CPU go above 90% for 30 seconds?"), Is.False);
    }

    [TestCase("Capture when CPU usage for editor.exe stays above 125% for 15 seconds", "editor.exe")]
    [TestCase("Capture when editor.exe uses more than 125% CPU for 15 seconds", "editor.exe")]
    [TestCase("Capture when editor.exe's CPU exceeds 125% for 15 seconds", "editor.exe")]
    [TestCase("Capture when CPU usage of \"Code Helper.exe\" exceeds 125% for 15 seconds", "Code Helper.exe")]
    [TestCase("Capture when CPU usage for notepad++.exe exceeds 125% for 15 seconds", "notepad++.exe")]
    public void BindsNamedCpuDraftToTheExecutableInThePrompt(string prompt, string target)
    {
        Assert.That(AiCaptureDraft.ScopeFromPrompt(prompt)?.Metric, Is.EqualTo(CaptureMetric.ApplicationCpu));
        var actual = AiCaptureDraft.FromPrompt(prompt, CaptureMetric.ApplicationCpu);
        Assert.That(actual, Is.EqualTo(new AiCaptureDraft(CaptureMetric.ApplicationCpu, 125, 15, target)));
        Assert.That(actual!.IsValid, Is.True);
    }

    [TestCase("Draft a capture rule for app CPU above 90% for 30 seconds")]
    [TestCase("Capture when editor.exe CPU exceeds 125% or viewer.exe CPU exceeds 120%")]
    [TestCase("Capture when CPU usage for ../editor.exe exceeds 125% for 15 seconds")]
    [TestCase("Capture when GPU temperature exceeds 90°C and memory pressure exceeds 92%")]
    public void AmbiguousOrInvalidTargetsDoNotFallBackToSystemCpu(string prompt)
    {
        Assert.That(AiCaptureDraft.ScopeFromPrompt(prompt)?.Metric, Is.Null);
    }

    [Test]
    public void DiskLatencySuggestionParsesLocallyWithTheDefaultRule()
    {
        var allPrompts = AiPromptSuggestions.Catalog().Single(group => group.Label == Strings.AiSuggestionsAll);
        var suggestion = allPrompts.Children!.Single(prompt => prompt.Label == Strings.AiSuggestionDiskRule);
        var (text, _, _) = suggestion.CreatePrompt(DateTime.Now);
        var defaults = CaptureRuleSetting.Defaults.Single(rule => rule.Metric == CaptureMetric.PrimaryDiskLatency);

        Assert.That(AiCaptureDraft.IsRequest(text), Is.True);
        Assert.That(AiCaptureDraft.ScopeFromPrompt(text)?.Metric, Is.EqualTo(defaults.Metric));
        Assert.That(AiCaptureDraft.FromPrompt(text, defaults.Metric),
            Is.EqualTo(new AiCaptureDraft(defaults.Metric, defaults.Threshold, defaults.Seconds)));
    }

    [Test]
    public void RejectsUnsupportedScopesAndChecksMetricSpecificLimits()
    {
        Assert.That(AiCaptureDraft.ScopeFromPrompt("Set a capture rule for secondary disk latency > 40 ms for 10 sec")?.Metric, Is.Null);
        Assert.That(AiCaptureDraft.ScopeFromPrompt("Set a capture rule for CPU temperature and disk latency")?.Metric, Is.Null);
        Assert.That(AiCaptureDraft.ScopeFromPrompt("Capture when CPU > 90% or CPU temperature > 85°C")?.Metric, Is.Null);
        Assert.That(AiCaptureDraft.ScopeFromPrompt("Set a capture rule for primary disk latency below 40 ms")?.Metric, Is.Null);
        Assert.That(AiCaptureDraft.FromPrompt("Capture when CPU temp > 85% for 20 seconds", CaptureMetric.CpuTemperature), Is.Null);
        Assert.That(new AiCaptureDraft(CaptureMetric.Cpu, 101, 30).IsValid, Is.False);
        Assert.That(new AiCaptureDraft(CaptureMetric.CpuTemperature, 150, 30).IsValid, Is.True);
        Assert.That(new AiCaptureDraft(CaptureMetric.CpuTemperature, 151, 30).IsValid, Is.False);
        Assert.That(new AiCaptureDraft(CaptureMetric.PrimaryDiskLatency, 60_000, 30).IsValid, Is.True);
        Assert.That(new AiCaptureDraft(CaptureMetric.PrimaryDiskLatency, 60_001, 30).IsValid, Is.False);
        Assert.That(new AiCaptureDraft(CaptureMetric.PrimaryDiskLatency, 0, 30).IsValid, Is.False);
        Assert.That(new AiCaptureDraft(CaptureMetric.PrimaryDiskLatency, 40, 301).IsValid, Is.False);
    }

    [Test]
    public void DraftToolAcceptsOnlyTheTwoValidatedFields()
    {
        using var input = JsonDocument.Parse("""{"content_block":{"type":"tool_use","id":"draft","name":"draft_capture_rule","input":{"threshold":184.5,"duration_seconds":12}}}""");
        var draft = new AiDataTool(AiDataSources.None, draftMetric: CaptureMetric.PrimaryDiskLatency);
        draft.ObserveClaude(input.RootElement, "content_block_start");
        Assert.That(draft.Complete().Single().CaptureDraft,
            Is.EqualTo(new AiCaptureDraft(CaptureMetric.PrimaryDiskLatency, 184.5, 12)));
        var temperature = new AiDataTool(AiDataSources.None, draftMetric: CaptureMetric.CpuTemperature);
        temperature.ObserveClaude(input.RootElement, "content_block_start");
        Assert.Throws<AiException>(() => temperature.Complete());
        var readOnly = new AiDataTool(AiDataSources.HardwareInfo);
        readOnly.ObserveClaude(input.RootElement, "content_block_start");
        Assert.Throws<AiException>(() => readOnly.Complete());

        using var invalid = JsonDocument.Parse("""{"threshold":90,"duration_seconds":12,"enabled":true}""");
        Assert.Throws<AiException>(() => AiCaptureDraft.Read(invalid.RootElement, CaptureMetric.Cpu));
    }

    [TestCase(CaptureMetric.Cpu)]
    [TestCase(CaptureMetric.CpuTemperature)]
    [TestCase(CaptureMetric.PrimaryDiskLatency)]
    [TestCase(CaptureMetric.GpuTemperature)]
    [TestCase(CaptureMetric.CommitUtilizationPercent)]
    [TestCase(CaptureMetric.PagingReadsPerSecond)]
    public void GuardsGlobalActivationAndReplacesOnlyTheSelectedRule(CaptureMetric metric)
    {
        var existingRule = new CaptureRuleSetting(metric, false, 90, 10);
        var unrelatedRule = new CaptureRuleSetting(
            metric == CaptureMetric.Cpu ? CaptureMetric.Memory : CaptureMetric.Cpu, true, 95, 5);
        var reviewed = new AutoCapturePreferences { Rules = [existingRule, unrelatedRule], CooldownMinutes = 13, Notify = true };
        var draft = new AiCaptureDraft(metric, 81, 3);
        Assert.That(draft.RequiresPreferences(reviewed), Is.True);
        var active = reviewed with { Enabled = true };
        Assert.That(draft.RequiresPreferences(active), Is.False);
        Assert.That(AiCaptureDraft.SameSettings(active, reviewed), Is.False);
        Assert.That(AiCaptureDraft.SameSettings(active with { Rules = [existingRule, unrelatedRule] }, active), Is.True);
        Assert.That(draft.Current(active), Is.EqualTo(existingRule));
        var saved = draft.Apply(active);
        Assert.That(saved.Rules, Is.EqualTo(new[] { draft.EnabledRule, unrelatedRule }));
        Assert.That(saved.CooldownMinutes, Is.EqualTo(13));
        Assert.That(saved.Notify, Is.True);
    }

    [Test]
    public void NamedCpuDraftUsesExactTargetForReviewCapacityAndReplacement()
    {
        var draft = new AiCaptureDraft(CaptureMetric.ApplicationCpu, 170, 15, "Editor.exe");
        var current = new CaptureRuleSetting(CaptureMetric.ApplicationCpu, false, 140, 10) { Target = "editor.EXE" };
        var other = current with { Target = "viewer.exe", Enabled = true };
        var reviewed = new AutoCapturePreferences { Rules = [other, current] };
        Assert.That(draft.Current(reviewed), Is.EqualTo(current));
        Assert.That(draft.RequiresPreferences(reviewed), Is.True);
        Assert.That(draft.Apply(reviewed).Rules, Is.EqualTo(new[] { other, draft.EnabledRule }));

        var full = reviewed with
        {
            Rules = [current, .. Enumerable.Range(0, AutoCapturePreferences.MaxTargetsPerMetric - 1)
                .Select(index => other with { Target = $"viewer{index}.exe" })]
        };
        Assert.That(draft.HasRoom(full), Is.True);
        Assert.That((draft with { Target = "new.exe" }).HasRoom(full), Is.False);
    }

    [Test]
    public void NamedCpuToolSuggestsOnlyConditionsAndCannotReplaceTheLocalTarget()
    {
        const string prompt = "Draft a capture rule for CPU usage for editor.exe at 120 percent for two minutes";
        Assert.That(AiCaptureDraft.ScopeFromPrompt(prompt), Is.EqualTo((CaptureMetric.ApplicationCpu, "editor.exe")));
        using var result = JsonDocument.Parse("""{"threshold":120,"duration_seconds":120}""");
        var condition = AiCaptureDraft.Read(result.RootElement, CaptureMetric.ApplicationCpu);
        Assert.That(condition.IsValid, Is.False);
        Assert.That((condition with { Target = "editor.exe" }).IsValid, Is.True);
        using var unexpected = JsonDocument.Parse("""{"threshold":120,"duration_seconds":120,"target":"other.exe"}""");
        Assert.Throws<AiException>(() => AiCaptureDraft.Read(unexpected.RootElement, CaptureMetric.ApplicationCpu));
    }
}
