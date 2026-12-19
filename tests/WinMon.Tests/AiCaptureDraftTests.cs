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
    [TestCase("Capture an incident when CPU temperature exceeds 85°C for 20 seconds", CaptureMetric.CpuTemperature, 85, 20)]
    [TestCase("Set a capture rule for primary-disk latency > 42.5 ms for 10 sec", CaptureMetric.PrimaryDiskLatency, 42.5, 10)]
    public void RecognizesExplicitDraftIntentAndCondition(string prompt, CaptureMetric metric, double threshold, int seconds)
    {
        Assert.That(AiCaptureDraft.IsRequest(prompt), Is.True);
        Assert.That(AiCaptureDraft.MetricFromPrompt(prompt), Is.EqualTo(metric));
        Assert.That(AiCaptureDraft.FromPrompt(prompt, metric), Is.EqualTo(new AiCaptureDraft(metric, threshold, seconds)));
        Assert.That(AiCaptureDraft.IsRequest("Why did my CPU go above 90% for 30 seconds?"), Is.False);
    }

    [Test]
    public void DiskLatencySuggestionParsesLocallyWithTheDefaultRule()
    {
        var allPrompts = AiPromptSuggestions.Catalog().Single(group => group.Label == Strings.AiSuggestionsAll);
        var suggestion = allPrompts.Children!.Single(prompt => prompt.Label == Strings.AiSuggestionDiskRule);
        var (text, _, _) = suggestion.CreatePrompt(DateTime.Now);
        var defaults = CaptureRuleSetting.Defaults.Single(rule => rule.Metric == CaptureMetric.PrimaryDiskLatency);

        Assert.That(AiCaptureDraft.IsRequest(text), Is.True);
        Assert.That(AiCaptureDraft.MetricFromPrompt(text), Is.EqualTo(defaults.Metric));
        Assert.That(AiCaptureDraft.FromPrompt(text, defaults.Metric),
            Is.EqualTo(new AiCaptureDraft(defaults.Metric, defaults.Threshold, defaults.Seconds)));
    }

    [Test]
    public void RejectsUnsupportedScopesAndChecksMetricSpecificLimits()
    {
        Assert.That(AiCaptureDraft.MetricFromPrompt("Set a capture rule for secondary disk latency > 40 ms for 10 sec"), Is.Null);
        Assert.That(AiCaptureDraft.MetricFromPrompt("Set a capture rule for CPU temperature and disk latency"), Is.Null);
        Assert.That(AiCaptureDraft.MetricFromPrompt("Capture when CPU > 90% or CPU temperature > 85°C"), Is.Null);
        Assert.That(AiCaptureDraft.MetricFromPrompt("Set a capture rule for primary disk latency below 40 ms"), Is.Null);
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
}
