using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Preferences;

namespace WinMon.Tests;

public sealed class AiCaptureDraftTests
{
    [Test]
    public void RecognizesExplicitDraftIntentAndValidatesTheCpuCondition()
    {
        const string prompt = "Capture an incident when CPU stays above 90% for 30 seconds";
        Assert.That(AiCaptureDraft.IsRequest(prompt), Is.True);
        Assert.That(AiCaptureDraft.Supports(prompt), Is.True);
        Assert.That(AiCaptureDraft.FromPrompt(prompt), Is.EqualTo(new AiCaptureDraft(90, 30)));
        Assert.That(AiCaptureDraft.IsRequest("Why did my CPU go above 90% for 30 seconds?"), Is.False);
        Assert.That(new AiCaptureDraft(0, 30).IsValid, Is.False);
        Assert.That(new AiCaptureDraft(90, 301).IsValid, Is.False);
    }

    [Test]
    public void DraftToolAcceptsOnlyTheTwoValidatedFields()
    {
        using var input = JsonDocument.Parse("""{"content_block":{"type":"tool_use","id":"draft","name":"draft_capture_rule","input":{"threshold_percent":84.5,"duration_seconds":12}}}""");
        var draft = new AiDataTool(AiDataSources.None, draftCaptureRule: true);
        draft.ObserveClaude(input.RootElement, "content_block_start");
        Assert.That(draft.Complete().Single().CaptureDraft, Is.EqualTo(new AiCaptureDraft(84.5, 12)));
        var readOnly = new AiDataTool(AiDataSources.HardwareInfo);
        readOnly.ObserveClaude(input.RootElement, "content_block_start");
        Assert.Throws<AiException>(() => readOnly.Complete());

        using var invalid = JsonDocument.Parse("""{"threshold_percent":90,"duration_seconds":12,"enabled":true}""");
        Assert.Throws<AiException>(() => AiCaptureDraft.Read(invalid.RootElement));
    }

    [Test]
    public void GuardsGlobalActivationAndReplacesOnlyTheCpuRule()
    {
        var cpu = new CaptureRuleSetting(CaptureMetric.Cpu, false, 90, 10);
        var memory = new CaptureRuleSetting(CaptureMetric.Memory, true, 95, 5);
        var reviewed = new AutoCapturePreferences { Rules = [cpu, memory], CooldownMinutes = 13, Notify = true };
        Assert.That(AiCaptureDraft.RequiresPreferences(reviewed), Is.True);
        var active = reviewed with { Enabled = true };
        Assert.That(AiCaptureDraft.RequiresPreferences(active), Is.False);
        Assert.That(AiCaptureDraft.SameSettings(active, reviewed), Is.False);
        Assert.That(AiCaptureDraft.SameSettings(active with { Rules = [cpu, memory] }, active), Is.True);
        var draft = new AiCaptureDraft(81, 3);
        var saved = draft.Apply(active);
        Assert.That(saved.Rules, Is.EqualTo(new[] { draft.EnabledRule, memory }));
        Assert.That(saved.CooldownMinutes, Is.EqualTo(13));
        Assert.That(saved.Notify, Is.True);
    }
}
