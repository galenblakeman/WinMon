using System.Collections.Concurrent;
using System.Diagnostics;
using ModelContextProtocol.Client;
using MonCore.Monitoring;
using NUnit.Framework;

namespace WinMon.Mcp.Tests;

[TestFixture]
[Category("Integration")]
public sealed class StdioTests
{
    [Test]
    public async Task RealServerInitializesDiscoversToolsAndInvokesSnapshotOverStdio()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var errors = new ConcurrentQueue<string>();
        var executable = Environment.GetEnvironmentVariable("WINMON_MCP_TEST_EXE");
        var assembly = typeof(SamplingOwner).Assembly.Location;
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "WinMon test",
            Command = executable ?? "dotnet",
            Arguments = executable is null
                ?
                [
                    "exec", "--runtimeconfig",
                    Path.ChangeExtension(typeof(StdioTests).Assembly.Location, ".runtimeconfig.json"), "--depsfile",
                    Path.ChangeExtension(typeof(StdioTests).Assembly.Location, ".deps.json"), assembly
                ]
                : [],
            WorkingDirectory = Path.GetTempPath(),
            EnvironmentVariables = new Dictionary<string, string?> { ["WINMON_MCP_DISABLE_LOCAL_APPROVAL"] = "1" },
            ShutdownTimeout = TimeSpan.FromSeconds(5),
            StandardErrorLines = line => errors.Enqueue(line)
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.That(tools.Select(tool => tool.Name), Is.EquivalentTo(new[]
        {
            "get_system_snapshot", "list_processes", "get_process_details", "sample_performance",
            "get_network_connections",
            "get_process_network_traffic", "get_background_app_traffic", "get_hardware_info", "list_crashes", "list_services", "get_usage",
            "get_performance_history",
            "list_capture_reports", "read_capture_report", "get_usage_history", "list_incident_bundles",
            "read_incident_bundle", "compare_incident_bundles",
            "get_resource_trends", "get_recorder_status", "get_resource_trend_summary", "get_detailed_history",
            "get_live_resource_health", "diagnose_system", "record_incident",
            "get_system_events", "get_network_reliability", "get_process_signature", "get_rolling_usage", "get_port_owner",
            "get_startup_apps", "get_capture_rules",
            "start_incident_watch", "get_incident_watch_status", "stop_incident_watch"
        }));
        Assert.That(tools.Where(tool => tool.Name is not ("record_incident" or "start_incident_watch" or
            "stop_incident_watch"))
            .All(tool => tool.ProtocolTool.Annotations?.ReadOnlyHint == true), Is.True);
        foreach (var name in new[] { "record_incident", "start_incident_watch", "stop_incident_watch" })
            Assert.That(tools.Single(tool => tool.Name == name).ProtocolTool.Annotations?.ReadOnlyHint, Is.False);
        Assert.That(tools.All(tool => tool.ProtocolTool.OutputSchema is not null), Is.True);
        foreach (var name in new[] { "list_services", "get_usage", "get_performance_history" })
        {
            var activity = await client.CallToolAsync(name, cancellationToken: timeout.Token);
            Assert.That(activity.IsError, Is.Not.True, name);
            Assert.That(activity.StructuredContent!.Value.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1), name);
        }

        var result = await client.CallToolAsync("get_system_snapshot", cancellationToken: timeout.Token);
        var json = result.StructuredContent!.Value;
        Assert.Multiple(() =>
        {
            Assert.That(json.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
            Assert.That(json.GetProperty("freshness").GetString(), Is.AnyOf("current", "stale", "unavailable"));
            Assert.That(json.TryGetProperty("timestampUtc", out _), Is.True);
            Assert.That(json.TryGetProperty("collectionError", out _), Is.True);
            Assert.That(result.IsError, Is.Not.True);
        });
        var diagnosis = await client.CallToolAsync("diagnose_system", cancellationToken: timeout.Token);
        var diagnosisData = diagnosis.StructuredContent!.Value.GetProperty("data");
        Assert.Multiple(() =>
        {
            Assert.That(diagnosis.IsError, Is.Not.True);
            Assert.That(diagnosisData.GetProperty("verdict").GetString(),
                Is.AnyOf("resourcePressureObserved", "noPressureObserved", "insufficientEvidence"));
            Assert.That(diagnosisData.GetProperty("coverage").GetArrayLength(), Is.InRange(1, 2));
        });

        var invalid = await client.CallToolAsync("list_processes", new Dictionary<string, object?> { ["limit"] = 0 },
            cancellationToken: timeout.Token);
        Assert.That(invalid.IsError, Is.True);
        var crashes = await client.CallToolAsync("list_crashes", new Dictionary<string, object?>
        {
            ["days"] = 1, ["limit"] = 1
        }, cancellationToken: timeout.Token);
        Assert.Multiple(() =>
        {
            Assert.That(crashes.IsError, Is.Not.True);
            Assert.That(crashes.StructuredContent!.Value.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
            Assert.That(
                crashes.StructuredContent.Value.GetProperty("data").GetProperty("coverage")
                    .TryGetProperty("oldestRetainedApplicationEvent", out _), Is.True);
            Assert.That(crashes.StructuredContent.Value.GetRawText(),
                Does.Not.Contain("appPath").And.Not.Contain("modulePath").And.Not.Contain("message"));
        });
        var archive = await client.CallToolAsync("get_usage_history", new Dictionary<string, object?>
        {
            ["startDate"] = "2000-01-01", ["endDate"] = "2000-01-02"
        }, cancellationToken: timeout.Token);
        Assert.That(archive.IsError, Is.Not.True);
        Assert.That(archive.StructuredContent!.Value.GetProperty("freshness").GetString(), Is.EqualTo("historical"));
        var lifetimeHistory = await client.CallToolAsync("get_performance_history", new Dictionary<string, object?>
        {
            ["pid"] = int.MaxValue, ["expectedStartToken"] = "1", ["expectedDomain"] = "WindowsFileTime"
        }, cancellationToken: timeout.Token);
        Assert.That(lifetimeHistory.IsError, Is.Not.True);
        Assert.That(lifetimeHistory.StructuredContent!.Value.GetProperty("status").GetString(),
            Is.EqualTo("notObserved"));
        var health = await client.CallToolAsync("get_live_resource_health", new Dictionary<string, object?>
        {
            ["includeSensorService"] = false
        }, cancellationToken: timeout.Token);
        Assert.That(health.IsError, Is.Not.True);
        var healthData = health.StructuredContent!.Value.GetProperty("data");
        Assert.That(healthData.GetProperty("volume").GetString(), Does.Match("^[A-Z]:$"));
        Assert.That(healthData.GetProperty("sensorServiceState").GetString(), Is.EqualTo("notRequested"));
        var hardware = await client.CallToolAsync("get_hardware_info", cancellationToken: timeout.Token);
        Assert.Multiple(() =>
        {
            Assert.That(hardware.IsError, Is.Not.True);
            Assert.That(hardware.StructuredContent!.Value.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
            Assert.That(hardware.StructuredContent.Value.GetProperty("status").GetString(),
                Is.AnyOf("ok", "partial", "unavailable"));
        });
        var traffic = await client.CallToolAsync("get_process_network_traffic",
            new Dictionary<string, object?> { ["limit"] = 1 }, cancellationToken: timeout.Token);
        Assert.Multiple(() =>
        {
            Assert.That(traffic.IsError, Is.Not.True);
            Assert.That(traffic.StructuredContent!.Value.GetProperty("returnedCount").GetInt32(),
                Is.LessThanOrEqualTo(1));
            Assert.That(traffic.StructuredContent.Value.GetRawText(),
                Does.Not.Contain("localEndpoint").And.Not.Contain("imagePath"));
        });

        var folder = Directory.CreateTempSubdirectory("WinMonMcpStdioIncidents-").FullName;
        try
        {
            var start = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
            var first = Path.Combine(folder, "first.wmincident");
            var second = Path.Combine(folder, "second.wmincident");
            SaveIncident(first, start, 40, 60, true);
            SaveIncident(second, start.AddMinutes(1), 80, 100, false);
            var read = await client.CallToolAsync("read_incident_bundle", new Dictionary<string, object?>
            {
                ["filePath"] = first
            }, cancellationToken: timeout.Token);
            Assert.Multiple(() =>
            {
                Assert.That(read.IsError, Is.True);
                Assert.That(read.StructuredContent!.Value.GetProperty("status").GetString(), Is.EqualTo("approvalRequired"));
                Assert.That(read.StructuredContent.Value.GetProperty("data").ValueKind, Is.EqualTo(System.Text.Json.JsonValueKind.Null));
            });
            var comparison = await client.CallToolAsync("compare_incident_bundles",
                new Dictionary<string, object?> { ["firstPath"] = first, ["secondPath"] = second },
                cancellationToken: timeout.Token);
            Assert.Multiple(() =>
            {
                Assert.That(comparison.IsError, Is.True);
                Assert.That(comparison.StructuredContent!.Value.GetProperty("status").GetString(), Is.EqualTo("approvalRequired"));
                Assert.That(comparison.StructuredContent.Value.GetRawText(), Does.Not.Contain(folder));
            });
            var watch = await client.CallToolAsync("start_incident_watch", new Dictionary<string, object?>
            {
                ["folder"] = folder, ["metric"] = "Cpu", ["threshold"] = 100,
                ["holdSeconds"] = 1, ["maximumSeconds"] = 30, ["maxCaptures"] = 1
            }, cancellationToken: timeout.Token);
            Assert.That(watch.IsError, Is.True);
            Assert.That(watch.StructuredContent!.Value.GetProperty("status").GetString(), Is.EqualTo("approvalRequired"));
            var stopped = await client.CallToolAsync("stop_incident_watch", cancellationToken: timeout.Token);
            Assert.Multiple(() =>
            {
                Assert.That(stopped.IsError, Is.Not.True);
                Assert.That(stopped.StructuredContent!.Value.GetProperty("data").GetProperty("status").GetString(),
                    Is.AnyOf("idle", "stopped", "unavailable"));
                Assert.That(Directory.GetFiles(folder, "WinMon-Mcp-*.wmincident"), Is.Empty);
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static void SaveIncident(string file, DateTimeOffset start, double first, double second,
        bool includeDiskTrace)
    {
        var observations = new[] { first, second }.Select((cpu, index) =>
            new IncidentObservation(new MonitorSample(start.AddSeconds(index), cpu, [], 0,
                MonotonicTimestamp: (index + 1) * Stopwatch.Frequency) { IntervalSeconds = 1 },
                null, [], null, null)).ToArray();
        var recording = new IncidentRecording(IncidentRecording.CurrentVersion, Stopwatch.Frequency,
            observations, CaptureMetric.Cpu, 0)
        {
            DiskTrace = includeDiskTrace
                ? new IncidentDiskTrace("C:", IncidentDiskTraceStatus.Recorded, start, start.AddSeconds(1),
                    1, 100, 0, 0, false, [new IncidentDiskProcess(123, 1, "worker", 1, 60, 40)])
                : null
        };
        recording.Save(file);
    }
}
