using System.Globalization;
using System.Net.NetworkInformation;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiPromptSuggestionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 0, 3, 0, TimeSpan.Zero);

    [Test]
    public void EveryStandaloneSuggestionHasARecognizedIntentAndValidParameters()
    {
        var catalog = AllPrompts();
        var direct = new (string Label, AiDataSources Sources)[]
        {
            (Strings.AiSuggestionTopCpu, AiDataSources.LivePerformance),
            (Strings.AiSuggestionSlowdown, AiDataSources.Slowdown),
            (Strings.AiSuggestionMemory, AiDataSources.MemoryPressure),
            (Strings.AiSuggestionGpuMemory, AiDataSources.GpuMemory),
            (Strings.AiSuggestionHealth, AiDataSources.SystemHealth),
            (Strings.AiSuggestionHardware, AiDataSources.LivePerformance | AiDataSources.HardwareInfo),
            (Strings.AiSuggestionTopApps, AiDataSources.AppUsage),
            (Strings.AiSuggestionAppUsage, AiDataSources.AppUsage),
            (Strings.AiSuggestionServices, AiDataSources.ServiceUsage),
            (Strings.AiSuggestionStartup, AiDataSources.StartupApps),
            (Strings.AiSuggestionNetworkTraffic, AiDataSources.NetworkTraffic),
            (Strings.AiSuggestionConnectionQuality, AiDataSources.NetworkReliability),
            (Strings.AiSuggestionTopAppsToday, AiDataSources.AppUsage),
            (Strings.AiSuggestionDiskHistory, AiDataSources.History),
            (Strings.AiSuggestionPeaks, AiDataSources.History),
            (Strings.AiSuggestionHistoryDay, AiDataSources.History | AiDataSources.AppUsage | AiDataSources.AppCrashes),
            (Strings.AiSuggestionCrashes, AiDataSources.AppCrashes),
            (Strings.AiSuggestionAppCrashes, AiDataSources.AppCrashes),
            (Strings.AiSuggestionTemperatureHistory, AiDataSources.History)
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
            Assert.That(catalog.Select(item => item.Label), Is.EquivalentTo(direct.Select(item => item.Label).Concat(
                [Strings.AiSuggestionDiskSpace, Strings.AiSuggestionRunningApp, Strings.AiSuggestionListener,
                    Strings.AiSuggestionCpuRule, Strings.AiSuggestionDiskRule, Strings.AiSuggestionTemperatureRule])));
        });
    }

    [Test]
    public void DurationQuestionsUseTheirStatedWindowsAndMetrics()
    {
        var catalog = AllPrompts();
        var (peaks, _, _) = Get(catalog, Strings.AiSuggestionPeaks);
        var (network, _, _) = Get(catalog, Strings.AiSuggestionNetworkTraffic);
        var (reliability, _, _) = Get(catalog, Strings.AiSuggestionConnectionQuality);
        var (today, _, _) = Get(catalog, Strings.AiSuggestionTopAppsToday);
        var (lastDay, _, _) = Get(catalog, Strings.AiSuggestionTopApps);
        var peakRequests = AiDataIntent.IdentifyRequests(peaks);
        var networkRequest = AiDataIntent.IdentifyRequests(network).Single();
        var reliabilityRequest = AiDataIntent.IdentifyRequests(reliability).Single();
        var networkRange = AiQuestionRange.Resolve(networkRequest, network, Now, TimeZoneInfo.Utc);
        var reliabilityRange = AiQuestionRange.Resolve(reliabilityRequest, reliability, Now, TimeZoneInfo.Utc);
        Assert.Multiple(() =>
        {
            Assert.That(peakRequests.Select(request => (request.Metric, request.HistoryMinutes)),
                Is.EquivalentTo(new[] { (AiSkillMetric.Cpu, (int?)30), (AiSkillMetric.DiskLatency, (int?)30) }));
            Assert.That(networkRequest.Metric, Is.EqualTo(AiSkillMetric.NetworkTotal));
            Assert.That(networkRange?.NetworkSeconds, Is.EqualTo(900));
            Assert.That(reliabilityRange?.NetworkSeconds, Is.EqualTo(1800));
            Assert.That(AiDataIntent.IdentifyRequests(today).Single().Period, Is.EqualTo(AiUsagePeriod.Today));
            Assert.That(AiDataIntent.IdentifyRequests(lastDay).Single().Period, Is.EqualTo(AiUsagePeriod.Last24Hours));
        });
    }

    [Test]
    public void DefaultsSelectTheFieldsAndHistoricalTimesStayValidAcrossMidnight()
    {
        var catalog = AllPrompts();
        var (diskHistory, _, _) = Get(catalog, Strings.AiSuggestionDiskHistory, "2026-12-18 23:58");
        var diskTime = AiQuestionRange.Resolve(AiDataIntent.IdentifyRequests(diskHistory).Single(),
            diskHistory, Now, TimeZoneInfo.Utc);
        var (temperature, _, _) = Get(catalog, Strings.AiSuggestionTemperatureHistory, "2026-12-18 23:58");
        var temperatureTime = AiQuestionRange.Resolve(AiDataIntent.IdentifyRequests(temperature).Single(),
            temperature, Now, TimeZoneInfo.Utc);
        var (crashes, _, _) = Get(catalog, Strings.AiSuggestionCrashes, "2026-12-18");
        var crashDay = AiQuestionRange.Resolve(AiDataIntent.IdentifyRequests(crashes).Single(), crashes, Now, TimeZoneInfo.Utc);
        var (appCrashes, _, _) = Get(catalog, Strings.AiSuggestionAppCrashes, Strings.AiSuggestionAppField);
        var (appUsage, _, _) = Get(catalog, Strings.AiSuggestionAppUsage, Strings.AiSuggestionAppField);
        Assert.Multiple(() =>
        {
            Assert.That(diskTime?.HistoryTime, Is.EqualTo("2026-12-18T23:58"));
            Assert.That(temperatureTime?.HistoryTime, Is.EqualTo("2026-12-18T23:58"));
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
        var context = new AiSuggestionContext(HasPortOwner: false, HasEarlierReadings: false, ListenerPort: null, Application: selected);
        var catalog = AllPrompts(context);
        var primary = AiPromptSuggestions.Catalog(context);
        var fallback = AllPrompts();
        var (running, _, _) = Get(catalog, Strings.AiSuggestionRunningApp, selected);
        var (primaryRunning, _, _) = Get(primary, Strings.AiSuggestionRunningApp, selected);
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
            Assert.That(withContext.Length, Is.EqualTo(standalone.Length));
            Assert.That(standalone.Select(item => item.Label), Does.Not.Contain(Strings.AiSuggestionPreviousPid));
            Assert.That(standalone.Select(item => item.Label), Does.Not.Contain(Strings.AiSuggestionEarlierReadings));
        });
    }

    private static void VerifyDraft(AiPromptSuggestion[] catalog, string label, CaptureMetric metric)
    {
        var defaults = CaptureRuleSetting.Defaults.Single(rule => rule.Metric == metric);
        var (text, _, _) = Get(catalog, label, defaults.Threshold.ToString(CultureInfo.InvariantCulture));
        Assert.That(AiCaptureDraft.IsRequest(text), Is.True, text);
        Assert.That(AiCaptureDraft.MetricFromPrompt(text), Is.EqualTo(metric), text);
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
