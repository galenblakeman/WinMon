using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;
using WinMon.Monitoring;

namespace WinMon.Tests;

public sealed class AiPromptSuggestionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 0, 3, 0, TimeSpan.Zero);

    [TestCase("de")]
    [TestCase("es")]
    [TestCase("fr")]
    [TestCase("ja")]
    [TestCase("ko")]
    [TestCase("pl")]
    [TestCase("pt-BR")]
    [TestCase("ru")]
    [TestCase("zh-Hans")]
    [NonParallelizable]
    public void LocalizedSuggestionsPreserveRoutingAndEditableFields(string language)
    {
        var previousCulture = Strings.Culture;
        try
        {
            Strings.SetCulture(CultureInfo.GetCultureInfo("en"));
            var english = Prompts();
            Strings.SetCulture(CultureInfo.GetCultureInfo(language));
            var localized = Prompts();
            Assert.That(localized, Has.Length.EqualTo(english.Length));
            Assert.Multiple(() =>
            {
                for (var index = 0; index < localized.Length; index++)
                {
                    var (text, start, length) = localized[index];
                    var original = english[index];
                    Assert.That(text, Is.Not.EqualTo(original.Text), original.Text);
                    Assert.That(AiLocalizedPrompts.ForRouting(text), Is.EqualTo(original.Text), text);
                    if (original.Length == 0) continue;
                    Assert.That(text.Substring(start, length),
                        Is.EqualTo(original.Text.Substring(original.Start, original.Length)), text);
                }
            });
        }
        finally
        {
            Strings.SetCulture(previousCulture);
        }

        static (string Text, int Start, int Length)[] Prompts() =>
            AllPrompts(new(true, true, 8443, "editor.exe"))
                .Append(AiInspectSelection.Usage("editor.exe", new DateOnly(2026, 12, 18), session: false))
                .Append(AiInspectSelection.Usage(null, new DateOnly(2026, 12, 18), session: false))
                .Append(AiInspectSelection.Usage("editor.exe", null, session: true))
                .Append(AiInspectSelection.Usage(null, null, session: true))
                .Select(item => item.CreatePrompt(Now.DateTime)).ToArray();
    }

    [Test]
    public void TemplateMatchingAgreesWithLazyRegexFields()
    {
        string[][] templates =
        [
            ["Why was ", " slow at ", "?"], ["", " を ", " で確認"], ["", "", " end"], ["a", "a", "a"], ["x", ""]
        ];
        string[] texts =
        [
            "Why was chrome.exe slow at 10:00?", "Why was a slow at b slow at c?", "Why was  slow at ?",
            "Why was a\nb slow at c?", "Why was a slow at b\n?", "Why was a slow at b", "Edge を 8443 で確認",
            "a を b を c で確認 で確認", "xy end", "xyz end end", "x end", "aaaaaaa", "aaa", "aaaa", "x\ny", "x", "xyz",
            "\n を b で確認"
        ];
        Assert.Multiple(() =>
        {
            foreach (var literals in templates)
            {
                var pattern = string.Join("(.+?)", literals.Select(Regex.Escape));
                var regex = new Regex($@"\A{pattern}\z");
                foreach (var text in texts)
                {
                    var match = regex.Match(text);
                    string[]? expected = match.Success
                        ? [.. match.Groups.Cast<Group>().Skip(1).Select(group => group.Value)]
                        : null;
                    Assert.That(AiLocalizedPrompts.MatchTemplate(literals, text), Is.EqualTo(expected),
                        $"{string.Join("|", literals)} / {text}");
                }
            }
        });
    }

    [Test]
    public void EveryStandaloneSuggestionHasARecognizedIntentAndValidParameters()
    {
        var catalog = AllPrompts();
        var direct = new (string Label, AiDataSources Sources)[]
        {
            (Strings.AiSuggestionTopCpu, AiDataSources.LivePerformance),
            (Strings.AiSuggestionTopMemory, AiDataSources.LivePerformance),
            (Strings.AiSuggestionSlowdown, AiDataSources.Slowdown),
            (Strings.AiSuggestionPastSlowdown, AiDataSources.Slowdown),
            (Strings.AiSuggestionVideoCall, AiDataSources.Slowdown),
            (Strings.AiSuggestionMemory, AiDataSources.MemoryPressure),
            (Strings.AiSuggestionGpuMemory, AiDataSources.GpuMemory),
            (Strings.AiSuggestionHealth, AiDataSources.SystemHealth),
            (Strings.AiSuggestionHardware, AiDataSources.LivePerformance | AiDataSources.HardwareInfo),
            (Strings.AiSuggestionTopApps, AiDataSources.AppUsage),
            (Strings.AiSuggestionAppUsage, AiDataSources.AppUsage),
            (Strings.AiSuggestionServices, AiDataSources.ServiceUsage),
            (Strings.AiSuggestionStartup, AiDataSources.StartupApps),
            (Strings.AiSuggestionNetworkNow, AiDataSources.NetworkTraffic),
            (Strings.AiSuggestionNetworkTraffic, AiDataSources.NetworkTraffic),
            (Strings.AiSuggestionConnectionQuality, AiDataSources.NetworkReliability),
            (Strings.AiSuggestionTopIoApps, AiDataSources.AppUsage),
            (Strings.AiSuggestionTopGpu, AiDataSources.LivePerformance),
            (Strings.AiSuggestionGpuHeat, AiDataSources.SystemHealth),
            (Strings.AiSuggestionMemoryChart, AiDataSources.History),
            (Strings.AiSuggestionLastTrigger, AiDataSources.SavedIncidents),
            (Strings.AiSuggestionPeaks, AiDataSources.History),
            (Strings.AiSuggestionHistoryDay, AiDataSources.History | AiDataSources.AppUsage | AiDataSources.AppCrashes),
            (Strings.AiSuggestionCrashes, AiDataSources.AppCrashes),
            (Strings.AiSuggestionAppCrashes, AiDataSources.AppCrashes),
            (Strings.AiSuggestionProcessHistory, AiDataSources.ProcessHistory),
            (Strings.AiSuggestionCpuChart, AiDataSources.History),
            (Strings.AiSuggestionWeeklyCharts, AiDataSources.History),
            (Strings.AiSuggestionTemperatureCharts, AiDataSources.History),
            (Strings.AiSuggestionDiskLatencyChart, AiDataSources.History),
            (Strings.AiSuggestionSavedIncidents, AiDataSources.SavedIncidents),
            (Strings.AiSuggestionCompareIncidents, AiDataSources.SavedIncidents),
            (Strings.AiSuggestionAppPorts, AiDataSources.AppPorts),
            (Strings.AiSuggestionSignature, AiDataSources.ProcessSignature),
            (Strings.AiSuggestionSystemEvents, AiDataSources.SystemEvents),
            (Strings.AiSuggestionDiskCompare, AiDataSources.History),
            (Strings.AiSuggestionCaptureRules, AiDataSources.CaptureRules)
        };

        Assert.Multiple(() =>
        {
            foreach (var (label, sources) in direct)
            {
                var (text, _, _) = Get(catalog, label);
                var requests = AiDataIntent.IdentifyRequests(text);
                Assert.That(requests.Aggregate(AiDataSources.None, (found, request) => found | request.Sources),
                    Is.EqualTo(sources), text);
                foreach (var request in requests)
                    Assert.That(AiQuestionRange.Resolve(request, text, Now, TimeZoneInfo.Utc), Is.Not.Null, text);
            }

            var (diskSpace, _, _) = Get(catalog, Strings.AiSuggestionDiskSpace);
            Assert.That(AiDiskCapacity.Matches(diskSpace), Is.True, diskSpace);
            var (runningApp, _, _) = Get(catalog, Strings.AiSuggestionRunningApp, Strings.AiSuggestionAppField);
            Assert.That(AiLiveProcessDetails.ParseApplication(runningApp), Is.EqualTo(Strings.AiSuggestionAppField));
            var (listener, _, _) = Get(catalog, Strings.AiSuggestionListener, Strings.AiSuggestionPortField);
            Assert.That(AiPortLookup.Parse(listener), Is.EqualTo(new AiPortLookup(443, TransportProtocol.Tcp, true)));
            VerifyDraft(catalog, Strings.AiSuggestionCpuRule, CaptureMetric.Cpu);
            VerifyDraft(catalog, Strings.AiSuggestionDiskRule, CaptureMetric.PrimaryDiskLatency);
            VerifyDraft(catalog, Strings.AiSuggestionTemperatureRule, CaptureMetric.CpuTemperature);
            VerifyDraft(catalog, Strings.AiSuggestionGpuRule, CaptureMetric.GpuTemperature);
            VerifyDraft(catalog, Strings.AiSuggestionCommitRule, CaptureMetric.CommitUtilizationPercent);
            VerifyDraft(catalog, Strings.AiSuggestionPagingRule, CaptureMetric.PagingReadsPerSecond);
            Get(catalog, Strings.AiSuggestionRecord, "60");
            var (diskCompare, _, _) = Get(catalog, Strings.AiSuggestionDiskCompare);
            Assert.That(AiDataIntent.IdentifyRequests(diskCompare).Select(request => request.Metric),
                Is.EqualTo(new[] { AiSkillMetric.Io, AiSkillMetric.SecondaryIo }), diskCompare);
            var (ports, _, _) = Get(catalog, Strings.AiSuggestionAppPorts, Strings.AiSuggestionAppField);
            Assert.That(AiDataIntent.IdentifyRequests(ports).Single().Application, Is.EqualTo(Strings.AiSuggestionAppField));
            Assert.That(catalog.Select(item => item.Label), Is.EquivalentTo(direct.Select(item => item.Label).Concat(
                [Strings.AiSuggestionDiskSpace, Strings.AiSuggestionRunningApp, Strings.AiSuggestionListener,
                    Strings.AiSuggestionCpuRule, Strings.AiSuggestionDiskRule, Strings.AiSuggestionTemperatureRule,
                    Strings.AiSuggestionGpuRule, Strings.AiSuggestionCommitRule, Strings.AiSuggestionPagingRule,
                    Strings.AiSuggestionAppCpuRule, Strings.AiSuggestionRecord])));
        });
    }

    [Test]
    public void NewHistorySuggestionsSelectAnExecutableAndUseExplicitChartRequests()
    {
        var catalog = AllPrompts(default(AiSuggestionContext) with { Application = "worker.exe" });
        var (history, _, _) = Get(catalog, Strings.AiSuggestionProcessHistory, "worker.exe");
        Assert.That(AiDataIntent.IdentifyRequests(history).Single().Application, Is.EqualTo("worker.exe"));
        foreach (var label in new[] { Strings.AiSuggestionCpuChart, Strings.AiSuggestionMemoryChart, Strings.AiSuggestionWeeklyCharts,
                     Strings.AiSuggestionTemperatureCharts, Strings.AiSuggestionDiskLatencyChart })
            Assert.That(AiChartReply.ExplicitRequest().IsMatch(Get(catalog, label).Text), Is.True);
        Assert.That(AiDataIntent.IdentifyRequests(Get(catalog, Strings.AiSuggestionWeeklyCharts).Text)
            .Select(request => request.Metric),
            Is.EquivalentTo(new[] { AiSkillMetric.Paging, AiSkillMetric.Commit, AiSkillMetric.Gpu }));
        var withSpacedName = AllPrompts(default(AiSuggestionContext) with { Application = "build worker.exe" });
        var (rule, _, _) = Get(withSpacedName, Strings.AiSuggestionAppCpuRule, "build worker.exe");
        var defaults = CaptureRuleSetting.Defaults.Single(setting => setting.Metric == CaptureMetric.ApplicationCpu);
        Assert.That(AiCaptureDraft.IsRequest(rule), Is.True);
        Assert.That(AiCaptureDraft.FromPrompt(rule, CaptureMetric.ApplicationCpu),
            Is.EqualTo(new AiCaptureDraft(CaptureMetric.ApplicationCpu, defaults.Threshold, defaults.Seconds, "build worker.exe")));
    }

    [Test]
    public void DurationQuestionsUseTheirStatedWindowsAndMetrics()
    {
        var catalog = AllPrompts();
        var (peaks, _, _) = Get(catalog, Strings.AiSuggestionPeaks);
        var (network, _, _) = Get(catalog, Strings.AiSuggestionNetworkTraffic);
        var (reliability, _, _) = Get(catalog, Strings.AiSuggestionConnectionQuality);
        var (topMemory, _, _) = Get(catalog, Strings.AiSuggestionTopMemory);
        var (topIo, _, _) = Get(catalog, Strings.AiSuggestionTopIoApps);
        var (videoCall, _, _) = Get(catalog, Strings.AiSuggestionVideoCall);
        var (lastDay, _, _) = Get(catalog, Strings.AiSuggestionTopApps);
        var peakRequests = AiDataIntent.IdentifyRequests(peaks);
        var networkRequest = AiDataIntent.IdentifyRequests(network).Single();
        var reliabilityRequest = AiDataIntent.IdentifyRequests(reliability).Single();
        var memoryChart = AiDataIntent.IdentifyRequests(Get(catalog, Strings.AiSuggestionMemoryChart).Text).Single();
        var topGpu = AiDataIntent.IdentifyRequests(Get(catalog, Strings.AiSuggestionTopGpu).Text).Single();
        var ioRequest = AiDataIntent.IdentifyRequests(topIo).Single();
        var videoCallRange = AiQuestionRange.Resolve(AiDataIntent.IdentifyRequests(videoCall).Single(), videoCall, Now, TimeZoneInfo.Utc);
        var networkRange = AiQuestionRange.Resolve(networkRequest, network, Now, TimeZoneInfo.Utc);
        var reliabilityRange = AiQuestionRange.Resolve(reliabilityRequest, reliability, Now, TimeZoneInfo.Utc);
        Assert.Multiple(() =>
        {
            Assert.That(peakRequests.Select(request => (request.Metric, request.HistoryMinutes)),
                Is.EquivalentTo(new[] { (AiSkillMetric.Cpu, (int?)30), (AiSkillMetric.DiskLatency, (int?)30) }));
            Assert.That(networkRequest.Metric, Is.EqualTo(AiSkillMetric.NetworkTotal));
            Assert.That(networkRange?.NetworkSeconds, Is.EqualTo(900));
            Assert.That(reliabilityRange?.NetworkSeconds, Is.EqualTo(1800));
            Assert.That(AiDataIntent.IdentifyRequests(topMemory).Single().Metric, Is.EqualTo(AiSkillMetric.Memory));
            Assert.That((memoryChart.Metric, memoryChart.HistoryMinutes), Is.EqualTo((AiSkillMetric.Memory, (int?)1440)));
            Assert.That(topGpu.Metric, Is.EqualTo(AiSkillMetric.Gpu));
            Assert.That((ioRequest.Metric, ioRequest.Period), Is.EqualTo((AiSkillMetric.Io, AiUsagePeriod.ThisWeek)));
            Assert.That((videoCallRange?.HistoryStart, videoCallRange?.HistoryEnd), Is.EqualTo((Now.AddMinutes(-10), Now)));
            Assert.That(AiDataIntent.IdentifyRequests(lastDay).Single().Period, Is.EqualTo(AiUsagePeriod.Last24Hours));
        });
    }

    [Test]
    public void DefaultsSelectTheFieldsAndHistoricalTimesStayValidAcrossMidnight()
    {
        var catalog = AllPrompts();
        var (slowdown, _, _) = Get(catalog, Strings.AiSuggestionPastSlowdown, "2026-12-18 23:58");
        var slowdownTime = AiQuestionRange.Resolve(AiDataIntent.IdentifyRequests(slowdown).Single(),
            slowdown, Now, TimeZoneInfo.Utc);
        var (crashes, _, _) = Get(catalog, Strings.AiSuggestionCrashes, "2026-12-18");
        var crashDay = AiQuestionRange.Resolve(AiDataIntent.IdentifyRequests(crashes).Single(), crashes, Now, TimeZoneInfo.Utc);
        var (appCrashes, _, _) = Get(catalog, Strings.AiSuggestionAppCrashes, Strings.AiSuggestionAppField);
        var (appUsage, _, _) = Get(catalog, Strings.AiSuggestionAppUsage, Strings.AiSuggestionAppField);
        Assert.Multiple(() =>
        {
            Assert.That(slowdownTime?.SlowdownTime, Is.EqualTo(Now.AddMinutes(-5)));
            Assert.That(crashDay?.CrashStart, Is.EqualTo(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero)));
            Assert.That(AiDataIntent.IdentifyRequests(appCrashes).Single().Application, Is.EqualTo(Strings.AiSuggestionAppField));
            Assert.That(AiDataIntent.IdentifyRequests(appUsage).Single(), Is.EqualTo(
                new AiSkillRequest(AiDataSources.AppUsage, Period: AiUsagePeriod.Yesterday, Application: Strings.AiSuggestionAppField)));
        });
    }

    [Test]
    public void AppSuggestionsSelectTheChosenExecutableOrTheExplorerFallback()
    {
        const string selected = "Example App.exe";
        var context = new AiSuggestionContext(false, false, null, selected, AiInspectSelection.Process(selected));
        var catalog = AllPrompts(context);
        var primary = AiPromptSuggestions.Catalog(context);
        var fallback = AllPrompts();
        var (running, _, _) = Get(catalog, Strings.AiSuggestionRunningApp, selected);
        var (primaryRunning, _, _) = Get(primary, Strings.AiInspectSelection, selected);
        var (usage, _, _) = Get(catalog, Strings.AiSuggestionAppUsage, selected);
        var (crashes, _, _) = Get(catalog, Strings.AiSuggestionAppCrashes, selected);
        Assert.Multiple(() =>
        {
            foreach (var label in new[] { Strings.AiSuggestionRunningApp, Strings.AiSuggestionAppUsage, Strings.AiSuggestionAppCrashes })
                Get(fallback, label, "explorer.exe");

            Assert.That(primaryRunning, Is.EqualTo(running));
            Assert.That(AiLiveProcessDetails.ParseApplication(running), Is.EqualTo(selected));
            Assert.That(AiDataIntent.IdentifyRequests(usage).Single().Application, Is.EqualTo(selected));
            Assert.That(AiDataIntent.IdentifyRequests(crashes).Single().Application, Is.EqualTo(selected));
        });
    }

    [Test]
    public void InspectSelectionUsesEachTabsSupportedOverviewAndPrefillsEditableTargets()
    {
        var tcp = new NetworkConnection(7, 1, TransportProtocol.Tcp, new(IPAddress.Loopback, 4567));
        var selected = new (AiPromptSuggestion Prompt, string Highlight, AiSkillRequest Request)[]
        {
            (AiInspectSelection.Service("wuauserv"), "wuauserv", new(AiDataSources.ServiceUsage, Application: "wuauserv")),
            (AiInspectSelection.Service(null, 123), "123", new(AiDataSources.ServiceUsage, ServiceHostPid: 123)),
            (AiInspectSelection.Connection("Example.exe", [tcp]), "Example.exe",
                new(AiDataSources.NetworkTraffic, AiSkillMetric.NetworkTotal, Application: "Example.exe")),
            (AiInspectSelection.Usage("Example.exe", new(2026, 12, 18), false), "Example.exe",
                new(AiDataSources.AppUsage, Period: AiUsagePeriod.CalendarDate, Application: "Example.exe", UsageDate: new(2026, 12, 18))),
            (AiInspectSelection.Usage("Example.exe", null, true), "Example.exe",
                new(AiDataSources.AppUsage, Application: "Example.exe")),
            (AiInspectSelection.Usage("Example.exe", null, false), "Example.exe",
                new(AiDataSources.AppUsage, Period: AiUsagePeriod.Last24Hours, Application: "Example.exe")),
            (AiInspectSelection.Startup("Example Helper"), "Example Helper",
                new(AiDataSources.StartupApps, Application: "Example Helper"))
        };
        var overviews = new (AiPromptSuggestion Prompt, AiDataSources Source)[]
        {
            (AiInspectSelection.Process(null), AiDataSources.LivePerformance),
            (AiInspectSelection.Service(null), AiDataSources.ServiceUsage),
            (AiInspectSelection.Connection(null, null), AiDataSources.NetworkTraffic),
            (AiInspectSelection.Usage(null, null, true), AiDataSources.AppUsage),
            (AiInspectSelection.Usage(null, new(2026, 12, 18), false), AiDataSources.AppUsage),
            (AiInspectSelection.Usage(null, null, false), AiDataSources.AppUsage),
            (AiInspectSelection.Startup(null), AiDataSources.StartupApps)
        };
        Assert.Multiple(() =>
        {
            foreach (var (prompt, highlight, request) in selected)
            {
                var (text, start, length) = prompt.CreatePrompt(Now.DateTime);
                Assert.That(text.Substring(start, length), Is.EqualTo(highlight), text);
                Assert.That(AiDataIntent.IdentifyRequests(text), Is.EqualTo(new[] { request }), text);
                Assert.That(AiQuestionRange.Resolve(request, text, Now, TimeZoneInfo.Utc), Is.Not.Null, text);
            }

            foreach (var (prompt, source) in overviews)
            {
                var (text, _, _) = prompt.CreatePrompt(Now.DateTime);
                var request = AiDataIntent.IdentifyRequests(text).Single();
                Assert.That(request.Sources, Is.EqualTo(source), text);
                Assert.That(AiQuestionRange.Resolve(request, text, Now, TimeZoneInfo.Utc), Is.Not.Null, text);
            }

            var (ownership, portStart, portLength) = AiInspectSelection.Connection(null, [tcp, tcp]).CreatePrompt(Now.DateTime);
            Assert.That(ownership.Substring(portStart, portLength), Is.EqualTo("4567"));
            Assert.That(AiPortLookup.Parse(ownership), Is.EqualTo(new AiPortLookup(4567, TransportProtocol.Tcp)));
            var udp = tcp with { Protocol = TransportProtocol.Udp };
            var (udpOwnership, _, _) = AiInspectSelection.Connection(null, [udp]).CreatePrompt(Now.DateTime);
            Assert.That(AiPortLookup.Parse(udpOwnership), Is.EqualTo(new AiPortLookup(4567, TransportProtocol.Udp)));
            var (ambiguous, _, _) = AiInspectSelection.Connection(null, [tcp, udp]).CreatePrompt(Now.DateTime);
            Assert.That(AiDataIntent.IdentifyRequests(ambiguous).Single().Sources, Is.EqualTo(AiDataSources.NetworkTraffic));
        });
    }

    [Test]
    public void StartupInspectionIncludesTheNamedDisabledEntryWithoutOtherEntriesOrCommandPaths()
    {
        StartupEntry entry = new("Example Helper", WindowsStartupSource.UserRun, @"C:\private\helper.exe", "", State: WindowsStartupState.Disabled);
        var other = entry with { Name = "Unrelated App", State = WindowsStartupState.Enabled };
        var data = AiStartupApps.Format(new([other, entry], true), null, Now, "Example Helper");

        Assert.That(data, Does.Contain("Example Helper").And.Contain(Strings.Disabled)
            .And.Not.Contain("Unrelated App").And.Not.Contain("private"));
        Assert.That(AiStartupApps.InspectionName(entry with { Name = entry.Command, DisplayName = "Example Helper" }),
            Is.EqualTo("Example Helper"));
        Assert.That(AiStartupApps.InspectionName(entry with { Name = entry.Command }), Is.Null);
    }

    [Test]
    public void ReusesListenerAndOffersFollowUpsOnlyWhenTheChatHasContext()
    {
        var standalone = AllPrompts();
        var withContext = AllPrompts(new(HasPortOwner: true, HasEarlierReadings: true, ListenerPort: 47993));
        var (listener, _, _) = Get(withContext, Strings.AiSuggestionListener, "47993");
        var (owner, _, _) = Get(withContext, Strings.AiSuggestionPreviousPid);
        Assert.Multiple(() =>
        {
            Assert.That(AiPortLookup.Parse(listener)?.Port, Is.EqualTo(47993));
            Assert.That(AiLiveProcessDetails.IsPortOwnerFollowUp(owner), Is.True);
            Assert.That(withContext.Select(item => item.Label), Does.Contain(Strings.AiSuggestionEarlierReadings));
            Assert.That(withContext.Select(item => item.Label), Does.Contain(Strings.AiSuggestionTopIoApps)
                .And.Contain(Strings.AiSuggestionTemperatureRule));
            Assert.That(withContext.Length, Is.EqualTo(standalone.Length + 2));
            Assert.That(standalone.Select(item => item.Label), Does.Not.Contain(Strings.AiSuggestionPreviousPid));
            Assert.That(standalone.Select(item => item.Label), Does.Not.Contain(Strings.AiSuggestionEarlierReadings));
        });
    }

    private static void VerifyDraft(AiPromptSuggestion[] catalog, string label, CaptureMetric metric)
    {
        var defaults = CaptureRuleSetting.Defaults.Single(rule => rule.Metric == metric);
        var (text, _, _) = Get(catalog, label, defaults.Threshold.ToString(CultureInfo.InvariantCulture));
        Assert.That(AiCaptureDraft.IsRequest(text), Is.True, text);
        Assert.That(AiCaptureDraft.ScopeFromPrompt(text)?.Metric, Is.EqualTo(metric), text);
        Assert.That(AiCaptureDraft.FromPrompt(text, metric),
            Is.EqualTo(new AiCaptureDraft(metric, defaults.Threshold, defaults.Seconds)), text);
    }

    private static AiPromptSuggestion[] AllPrompts(AiSuggestionContext context = default) =>
        AiPromptSuggestions.Catalog(context).Single(group => group.Label == Strings.AiSuggestionsAll).Children!;

    private static (string Text, int Start, int Length) Get(AiPromptSuggestion[] catalog, string label, string? selection = null)
    {
        var result = catalog.Single(item => item.Label == label).CreatePrompt(Now.DateTime);
        if (selection is not null)
            Assert.That(result.Text.Substring(result.Start, result.Length), Is.EqualTo(selection), result.Text);
        return result;
    }
}
