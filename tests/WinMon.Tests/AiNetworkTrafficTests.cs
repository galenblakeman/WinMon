using System.Net;
using System.Text.Json;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiNetworkTrafficTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 18, 0, 0, TimeSpan.Zero);

    [TestCase("Which apps are sending or receiving the most?", false)]
    [TestCase("Which apps uploaded the most bytes?", true)]
    [TestCase("Show network traffic by app", false)]
    public void NetworkQuestionsRouteToTheConnectionsSkill(string question, bool totals)
    {
        Assert.That(AiDataIntent.Identify(question), Is.EqualTo(new AiSkillRequest(AiDataSources.NetworkTraffic,
            totals ? AiSkillMetric.NetworkTotal : AiSkillMetric.NetworkRate)));
    }

    [TestCase("Which apps are using the network right now?", false)]
    [TestCase("Which processes are using the most internet?", false)]
    [TestCase("What's using all my bandwidth?", false)]
    [TestCase("What is using the Wi-Fi right now?", false)]
    [TestCase("Show top apps by network usage", false)]
    [TestCase("Show network usage by app", false)]
    [TestCase("Which apps used the most network in the last 10 minutes?", true)]
    public void NetworkUseQuestionsRankTrafficInsteadOfCpu(string question, bool totals)
    {
        var request = AiDataIntent.IdentifyRequests(question).Single();
        Assert.That(request, Is.EqualTo(new AiSkillRequest(AiDataSources.NetworkTraffic,
            totals ? AiSkillMetric.NetworkTotal : AiSkillMetric.NetworkRate)));
        Assert.That(AiQuestionRange.Resolve(request, question, Now, TimeZoneInfo.Utc), Is.Not.Null);
    }

    [TestCase("Which apps used the most network in the last 3 hours?", 3)]
    [TestCase("Which apps downloaded the most in the past 2 days?", 48)]
    [TestCase("Which apps used the most bandwidth overnight?", 12)]
    [TestCase("Which apps used the most network while WinMon was closed?", 24)]
    public void PastHoursOfTrafficReadBackgroundCollection(string question, int hours)
    {
        var request = AiDataIntent.IdentifyRequests(question).Single();
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.NetworkTraffic));
        Assert.That(AiQuestionRange.Resolve(request, question, Now, TimeZoneInfo.Utc)?.BackgroundTrafficHours,
            Is.EqualTo(hours));
    }

    [Test]
    public void BackgroundTrafficRanksBothDirectionsAndNotesWhatIsMissing()
    {
        var read = new BackgroundAppTrafficResult(new AppTrafficPeriod(
            [
                new(@"C:\Apps\Fixture Sender.exe", "Fixture Sender.exe", 2_000, 9_000_000),
                new(@"C:\Apps\Fixture Reader.exe", "Fixture Reader.exe", 5_000_000, 1_000),
                new(AppTrafficArchive.OtherAppsKey, "", 10, 10)
            ], 7200, 2, 1, Now.AddHours(-2), Now.AddHours(-1)),
            Now.AddHours(-2), Now, OwnRecorded: true, FilesRead: 1, FilesUnreadable: 1, FilesDamaged: 0);
        AiLead? lead = null;

        var (context, status) = AiNetworkTraffic.Background(read, null, value => lead = value);
        var lines = context!.Split('\n');
        Assert.Multiple(() =>
        {
            Assert.That(status, Is.Empty);
            Assert.That(lines[0], Is.EqualTo(Strings.AiBackgroundAppTraffic));
            Assert.That(lines, Does.Contain(Strings.Format(Strings.AiBackgroundTrafficCoverage, 2, 2, 1)));
            Assert.That(lines, Does.Contain(Strings.AiBackgroundTrafficOtherAccounts));
            Assert.That(lines, Does.Contain($"1. Fixture Reader.exe · {Strings.ConnectionsReceived}: ≈ {UsageText.Bytes(5_000_000)}"));
            Assert.That(lines, Does.Contain($"1. Fixture Sender.exe · {Strings.ConnectionsSent}: ≈ {UsageText.Bytes(9_000_000)}"));
            Assert.That(lead?.Process, Is.EqualTo("Fixture Sender.exe"));
        });

        var (named, _) = AiNetworkTraffic.Background(read, "Fixture Reader", null);
        Assert.That(named, Does.Contain("Fixture Reader.exe").And.Not.Contain("Fixture Sender.exe"));
        Assert.That(AiNetworkTraffic.Background(read, "Absent App", null),
            Is.EqualTo(((string?)null, Strings.AiBackgroundTrafficNone)));
        Assert.That(AiNetworkTraffic.Background(null, null, null),
            Is.EqualTo(((string?)null, Strings.AiBackgroundTrafficNone)));
    }

    [TestCase("Which app is using the network drive?")]
    [TestCase("What processes use network service account?")]
    [TestCase("Which apps used the most network and CPU yesterday?")]
    public void NetworkNamesAndRecordedCombinationsAreLeftToTheModel(string question) =>
        Assert.That(AiDataIntent.IdentifyRequests(question), Is.Empty);

    [TestCase("Which apps are using the most network and CPU?", new[] { AiSkillMetric.Cpu })]
    [TestCase("Which apps are using the most CPU and network right now?", new[] { AiSkillMetric.Cpu })]
    [TestCase("Which apps are using the most CPU, memory and network?", new[] { AiSkillMetric.Cpu, AiSkillMetric.Memory })]
    public void NetworkWithOtherResourcesRanksEachOfThem(string question, object metrics)
    {
        var requests = AiDataIntent.IdentifyRequests(question);
        Assert.That(requests, Is.EqualTo(((AiSkillMetric[])metrics)
            .Select(metric => new AiSkillRequest(AiDataSources.LivePerformance, metric))
            .Prepend(new AiSkillRequest(AiDataSources.NetworkTraffic, AiSkillMetric.NetworkRate))));
        Assert.That(requests.All(request => AiQuestionRange.Resolve(request, question, Now, TimeZoneInfo.Utc) is not null), Is.True);
    }

    [TestCase("Which apps are using the most CPU while the network is slow?")]
    [TestCase("Which processes are using the most CPU right now?")]
    public void NetworkMentionsKeepTheRequestedCpuRanking(string question) =>
        Assert.That(AiDataIntent.IdentifyRequests(question).Single(),
            Is.EqualTo(new AiSkillRequest(AiDataSources.LivePerformance, AiSkillMetric.Cpu)));

    [Test]
    public void UsesGroupedConnectionsCountersAndRanksTheTwoDirectionsSeparately()
    {
        var capture = Fixture();
        var rates = AiNetworkTraffic.Capture(true, capture, [], Now, false, 300).Context;
        var history = new[]
        {
            capture with
            {
                Sample = capture.Sample with { Timestamp = Now.AddSeconds(-5) },
                Network = capture.Network! with
                {
                    Processes = capture.Network.Processes.Select(reading => reading with
                        { ReceivedBytes = 0, SentBytes = 0 }).ToArray()
                }
            },
            capture
        };
        var totals = AiNetworkTraffic.Capture(true, capture, history, Now, true, 300).Context;
        Assert.That(rates, Does.Contain($"{Strings.ConnectionsReceiveRate}\n1. Fixture Receiver")
            .And.Contain($"{Strings.ConnectionsSendRate}\n1. Fixture Sender")
            .And.Contain(ConnectionsView.NetworkRate(9_000)).And.Not.Contain("203.0.113.42").And.Not.Contain(@"C:\private"));
        Assert.That(totals, Does.Contain($"{Strings.ConnectionsReceived}\n1. Fixture Receiver")
            .And.Contain($"{Strings.ConnectionsSent}\n1. Fixture Sender").And.Contain("≈"));
    }

    [TestCase("How much did Fixture Sender upload in the last 15 minutes?")]
    [TestCase("Show network traffic for Fixture Sender over the last 15 minutes")]
    public void NamedTrafficUsesOnlyTheMatchingAppAndItsCoverage(string question)
    {
        var request = AiDataIntent.Identify(question);
        Assert.That(request, Is.EqualTo(new AiSkillRequest(AiDataSources.NetworkTraffic, AiSkillMetric.NetworkTotal,
            Application: "Fixture Sender")));
        var range = AiQuestionRange.Resolve(request, question, Now, TimeZoneInfo.Utc);
        Assert.That(range?.NetworkSeconds, Is.EqualTo(900));
        var capture = Fixture();
        var baseline = capture with
        {
            Sample = capture.Sample with { Timestamp = Now.AddMinutes(-2) },
            Network = capture.Network! with { Processes = capture.Network.Processes.Select(reading =>
                reading with { ReceivedBytes = 0, SentBytes = 0 }).ToArray() }
        };
        var snapshot = AiNetworkTraffic.Capture(true, capture, [baseline, capture], Now, true, 900, request.Application);
        Assert.That(snapshot.Context, Does.Contain("Fixture Sender").And.Contain("≈")
            .And.Contain(Strings.Format(Strings.ConnectionsTrafficCoverage, 120))
            .And.Not.Contain("Fixture Receiver").And.Not.Contain("private"));
    }

    [Test]
    public void NetworkRange_UsesRequestedMinutesInsteadOfConnectionsSetting()
    {
        const string question = "Which apps downloaded the most bytes in the last 2 minutes?";
        var request = AiDataIntent.Identify(question);
        Assert.That(request.Metric, Is.EqualTo(AiSkillMetric.NetworkTotal));
        var range = AiQuestionRange.Resolve(request, question, Now, TimeZoneInfo.Utc);
        Assert.That(range?.NetworkSeconds, Is.EqualTo(120));

        var capture = Fixture();
        var baseline = capture with
        {
            Sample = capture.Sample with { Timestamp = Now.AddMinutes(-2) },
            Network = capture.Network! with
            {
                Processes = capture.Network.Processes.Select(reading => reading with
                    { ReceivedBytes = 0, SentBytes = 0 }).ToArray()
            }
        };
        var totals = AiNetworkTraffic.Capture(true, capture, [baseline, capture], Now, true,
            range.GetValueOrDefault().NetworkSeconds.GetValueOrDefault());
        Assert.That(totals.Context, Does.Contain(Strings.Format(Strings.GaugePeakWindowMinutes, 2))
            .And.Contain(Strings.Format(Strings.ConnectionsTrafficCoverage, 120)));
    }

    [TestCase("Which apps downloaded the most bytes yesterday?", TestName = "NetworkRange_CalendarDayNeedsClarification")]
    [TestCase("Which apps used the most network today?", TestName = "NetworkRange_NetworkUseTodayNeedsClarification")]
    [TestCase("Which apps downloaded the most bytes in the last 45 minutes?", TestName = "NetworkRange_OverLimitNeedsClarification")]
    public void NetworkRange_UnsupportedPeriodAsksForClarification(string question)
    {
        var request = AiDataIntent.Identify(question);
        Assert.That(request.Sources, Is.EqualTo(AiDataSources.NetworkTraffic));
        Assert.That(AiQuestionRange.Resolve(request, question, Now, TimeZoneInfo.Utc), Is.Null);
    }

    [Test]
    public void ReportsDisabledWarmingAndStaleObservationsWithoutInventingRankings()
    {
        var capture = Fixture();
        Assert.That(AiNetworkTraffic.Capture(false, capture, [], Now, false, 300),
            Is.EqualTo(((string?)null, Strings.NetworkProcessMonitoringDisabled)));
        Assert.That(AiNetworkTraffic.Capture(true, capture, [], Now.AddSeconds(5), false, 300),
            Is.EqualTo(((string?)null, Strings.NetworkProcessMonitoringUnavailable)));
        var warming = capture with { Network = capture.Network! with { Quality = ProcessNetworkQuality.WarmingUp } };
        Assert.That(AiNetworkTraffic.Capture(true, warming, [], Now, false, 300),
            Is.EqualTo(((string?)null, Strings.NetworkProcessMonitoringWarmingUp)));
    }

    [TestCase(null, (int)AiSkillMetric.NetworkRate)]
    [TestCase("network_total", (int)AiSkillMetric.NetworkTotal)]
    [TestCase("io", -1)]
    public void NetworkToolUsesItsOwnMetrics(string? metric, int expected)
    {
        var input = new Dictionary<string, string> { ["scope"] = "network_traffic" };
        if (metric is not null) input["metric"] = metric;
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new { type = "tool_use", id = "network_1", name = "read_winmon_data", input }
        }));
        var tool = new AiDataTool(AiDataSources.NetworkTraffic);
        tool.ObserveClaude(block.RootElement, "content_block_start");
        if (expected < 0) Assert.That(tool.Complete().Single().Rejection, Is.Not.Null);
        else Assert.That(tool.Complete().Single().Request,
            Is.EqualTo(new AiSkillRequest(AiDataSources.NetworkTraffic, (AiSkillMetric)expected)));
    }

    [TestCase("network_rate", null, (int)AiSkillMetric.NetworkRate)]
    [TestCase("network_total", null, (int)AiSkillMetric.NetworkTotal)]
    [TestCase("network_rate", "chrome", (int)AiSkillMetric.NetworkRate)]
    public void LiveScopeNetworkMetricsUseTheOfferedNetworkSkill(string metric, string? application, int expected)
    {
        var input = new Dictionary<string, string>
            { ["scope"] = "live_performance", ["metric"] = metric };
        if (application is not null) input["application"] = application;
        using var block = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            content_block = new
            {
                type = "tool_use", id = "network_alias", name = "read_winmon_data",
                input
            }
        }));
        var tool = new AiDataTool(AiDataSources.LivePerformance | AiDataSources.NetworkTraffic);
        tool.ObserveClaude(block.RootElement, "content_block_start");

        Assert.That(tool.Complete().Single().Request,
            Is.EqualTo(new AiSkillRequest(AiDataSources.NetworkTraffic, (AiSkillMetric)expected,
                Application: application)));
    }

    private static ConnectionCapture Fixture()
    {
        ProcessUsage[] owners =
        [
            new(81, 1, "fixture-download", 0) { ImagePath = @"C:\private\rx.exe", AppName = "Fixture Receiver" },
            new(82, 1, "fixture-download", 0) { ImagePath = @"C:\private\rx.exe", AppName = "Fixture Receiver" },
            new(83, 1, "fixture-upload", 0) { ImagePath = @"C:\private\tx.exe", AppName = "Fixture Sender" }
        ];
        var frame = new NetworkConnectionsFrame(owners.Select(owner => new NetworkConnection(owner.ProcessId,
                owner.CreationTicks, TransportProtocol.Tcp, new(IPAddress.Loopback, 4040),
                new(IPAddress.Parse("203.0.113.42"), 443))).ToArray(),
            NetworkAddressFamilyStatus.Success, NetworkAddressFamilyStatus.Success);
        var network = new ProcessNetworkFrame(100, 10, ProcessNetworkQuality.Provisional,
            [new(81, 1, 40_000, 10, 4_000, 10), new(82, 1, 50_000, 10, 5_000, 10),
                new(83, 1, 60_000, 70_000, 6_000, 7_000)]);
        return new(new(Now, 1, owners, 0), frame, owners, network);
    }
}
