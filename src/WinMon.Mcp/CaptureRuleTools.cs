using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private readonly SemaphoreSlim _captureRulesSlot = new(1, 1);

    [McpServerTool(Name = "get_capture_rules", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Read saved desktop automatic capture configuration, including enabled rules, alerts that only notify, thresholds and cooldown. Does not change settings or establish that a desktop is running. Probe addresses, capture folders, and private paths are excluded.")]
    public async Task<CallToolResult> GetCaptureRules(CancellationToken cancellationToken = default)
    {
        using var slotLease = await TryEnterAsync(_captureRulesSlot, cancellationToken);
        if (slotLease is null) return Busy();
        try
        {
            var path = Path.Combine(diagnosisDataDirectory ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMon"),
                "settings.json");
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return Historical("unavailable");
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                4096, FileOptions.Asynchronous);
            if (file.Length > 1024 * 1024) return Historical("unavailable");
            using var document = await JsonDocument.ParseAsync(file, cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("AutoCapture", out var capture) || capture.ValueKind != JsonValueKind.Object)
                return Historical("notObserved");
            var settings = capture.Deserialize<CaptureRuleReadSettings>(Responses.Json);
            if (settings is null) return Historical("unavailable");
            CaptureRuleSetting[] rules =
            [
                .. CaptureRuleSetting.NormalizeRules(settings.Rules ?? []),
                CaptureRuleSetting.NormalizeNotResponding(settings.NotResponding)
            ];
            var rows = rules.Where(rule => rule.Enabled).Select(rule => new CaptureRuleObservation(
                rule.Metric.ToString(), rule.Threshold, rule.Seconds, rule.IsProbe,
                !rule.IsTargeted || rule.IsProbe || rule.Target.IndexOfAny(['/', '\\', ':']) >= 0
                    ? null : Responses.Text(rule.Target), rule.AlertOnly)).ToArray();
            var alerts = AlertSetting.NormalizeAlerts(settings.Alerts).Where(alert => alert.Enabled)
                .Select(alert => new AlertObservation(alert.Condition.ToString(), alert.Seconds,
                    alert.IsDiskSpace ? alert.FreeGiB : null,
                    alert.IsDiskSpace || alert.Target.IndexOfAny(['/', '\\', ':']) >= 0
                        ? null : Responses.Text(alert.Target))).ToArray();
            return Historical("ok", new { settings.Enabled, cooldownMinutes = Math.Clamp(settings.CooldownMinutes, 1, 1440),
                disabledRuleCount = rules.Length - rows.Length, enabledRules = rows, enabledAlerts = alerts }, rows.Length);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Historical("notObserved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return Historical("unavailable");
        }
    }
}

internal sealed record CaptureRuleReadSettings(bool Enabled = false, int CooldownMinutes = 5,
    CaptureRuleSetting[]? Rules = null, AlertSetting[]? Alerts = null, CaptureRuleSetting? NotResponding = null);
internal sealed record CaptureRuleObservation(string Metric, double Threshold, int Seconds, bool ProbeRule, string? Target,
    bool AlertOnly);
internal sealed record AlertObservation(string Condition, int Seconds, double? FreeGiB, string? Target);
