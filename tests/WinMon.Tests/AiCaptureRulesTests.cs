using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiCaptureRulesTests
{
    [Test]
    public void ListsEnabledRulesWithoutTheFolderOrProbeAddresses()
    {
        var settings = new AutoCapturePreferences
        {
            Enabled = true,
            CooldownMinutes = 7,
            Folder = @"C:\private\captures",
            Rules =
            [
                new(CaptureMetric.Cpu, true, 90, 10),
                new(CaptureMetric.ApplicationCpu, true, 50, 30) { Target = "chrome.exe" },
                new(CaptureMetric.NetworkProbeLatency, true, 150, 3) { Target = "192.0.2.1" }
            ]
        };

        var text = AiCaptureRules.Format(settings, new ResourceSample());

        var withAlerts = AiCaptureRules.Format(settings with
        {
            Rules = [settings.Rules[0] with { AlertOnly = true }],
            Alerts = [new AlertSetting(AlertCondition.ServiceStopped, true, 5) { Target = "Spooler" }]
        }, new ResourceSample());
        Assert.That(withAlerts, Does.Contain(" 10 s · " + Strings.AlertOnly)
            .And.Contain(Strings.Format(Strings.AlertServiceStopped, "Spooler") + " · " + Strings.AlertOnly));

        var offCount = settings.Normalized().AllRules.Length - 3;
        Assert.That(text, Does.StartWith($"{Strings.AutoCaptureHeading} · {Strings.SettingsOn}")
            .And.Contain(Strings.Format(Strings.AiCaptureRulesCooldown, 7))
            .And.Contain(Strings.Format(Strings.AutoCaptureRuleText, Strings.CPU,
                CaptureReportText.Value(CaptureMetric.Cpu, 90), 10))
            .And.Contain("chrome.exe")
            .And.Contain(Strings.Format(Strings.AiCaptureRulesOff, offCount))
            .And.Not.Contain("192.0.2.1").And.Not.Contain("private"));
    }

    [Test]
    public void SaysWhenNoRuleIsEnabled()
    {
        var settings = new AutoCapturePreferences
        {
            Rules = CaptureRuleSetting.Defaults.Select(rule => rule with { Enabled = false }).ToArray()
        };
        Assert.That(AiCaptureRules.Format(settings, new ResourceSample()),
            Does.StartWith($"{Strings.AutoCaptureHeading} · {Strings.SettingsOff}").And.Contain(Strings.AiCaptureRulesNone));
    }

    [TestCase("""{"scope":"capture_rules"}""", true)]
    [TestCase("""{"scope":"capture_rules","application":"chrome.exe"}""", false)]
    public void ModelToolAcceptsOnlyTheScope(string json, bool valid)
    {
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new { type = "tool_use", id = "case_1", name = "read_winmon_data",
                input = JsonSerializer.Deserialize<JsonElement>(json) }
        }));
        var tool = new AiDataTool(AiDataSources.CaptureRules);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        if (valid)
            Assert.That(tool.Complete().Single().Request, Is.EqualTo(new AiSkillRequest(AiDataSources.CaptureRules)));
        else
            Assert.That(tool.Complete().Single().Rejection, Is.Not.Null);
    }
}
