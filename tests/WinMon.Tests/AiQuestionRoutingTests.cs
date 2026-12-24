using System.Globalization;
using NUnit.Framework;
using WinMon.Ai;

namespace WinMon.Tests;

/// <summary>
/// Realistic questions and the reads they start before a model is involved. Each skill's own fixture covers its
/// wording variants and time-range resolution.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class AiQuestionRoutingTests
{
    // Live performance
    [TestCase("What's using the most CPU?", "LivePerformance Cpu")]
    [TestCase("Which app is using the most memory right now?", "LivePerformance Memory")]
    [TestCase("Which processes are using the most GPU right now?", "LivePerformance Gpu")]
    [TestCase("Show the top 10 processes by memory", "LivePerformance Memory")]
    [TestCase("Show my process GPU usage", "LivePerformance Gpu")]
    [TestCase("Which programs are using the most memory?", "LivePerformance Memory")]
    [TestCase("What's using the most CPU, memory and disk?", "LivePerformance Cpu + LivePerformance Memory + LivePerformance Io")]
    // App usage
    [TestCase("What apps used the most disk today?", "AppUsage Io Today")]
    [TestCase("Which programs used the most CPU in the last 7 days?", "AppUsage Cpu LastSevenDays")]
    [TestCase("Show app usage since WinMon started", "AppUsage Cpu")]
    [TestCase("Which apps used the most CPU on 2026-12-17?", "AppUsage Cpu CalendarDate 2026-12-17")]
    [TestCase("Which apps used the most CPU and disk today?", "AppUsage Cpu Today + AppUsage Io Today")]
    // Live performance and app usage together
    [TestCase("Show current readings and app usage", "LivePerformance, AppUsage Cpu")]
    // Network traffic
    [TestCase("What's using my internet?", "NetworkTraffic NetworkRate")]
    [TestCase("Which app sent the most data in the last 30 minutes?", "NetworkTraffic NetworkTotal")]
    [TestCase("Which apps used the most data in the last 10 minutes?", "NetworkTraffic NetworkTotal")]
    // History
    [TestCase("Show CPU peaks in the last 30 minutes", "History Cpu 30m")]
    [TestCase("Plot CPU usage for the last hour", "History Cpu 60m")]
    [TestCase("Show secondary disk latency today", "History SecondaryDiskLatency interval")]
    [TestCase("Chart CPU and GPU temperatures over the last 24 hours", "History CpuTemperature 1440m + History GpuTemperature 1440m")]
    [TestCase("Show CPU and memory peaks over the last hour", "History Cpu 60m + History Memory 60m")]
    // Saved incidents
    [TestCase("List the last 5 captures", "SavedIncidents Cpu")]
    [TestCase("Compare the last two CPU incidents", "SavedIncidents Cpu")]
    [TestCase("Compare incident #1A2B3C4D and #5E6F7A8B using memory", "SavedIncidents Cpu")]
    [TestCase("What triggered the last capture?", "SavedIncidents Cpu")]
    // Crashes
    [TestCase("Show recent crashes", "AppCrashes Cpu")]
    // System health
    [TestCase("Show my GPU fan speed", "SystemHealth Cpu")]
    // Disk capacity
    [TestCase("How much space is left on my drive?", "DiskCapacity Cpu")]
    [TestCase("Is my disk full?", "DiskCapacity Cpu")]
    // Memory pressure and GPU memory
    [TestCase("Show GPU memory usage", "GpuMemory Cpu")]
    [TestCase("What is using my VRAM?", "GpuMemory Cpu")]
    [TestCase("Which app is using the most GPU memory right now?", "GpuMemory Cpu")]
    [TestCase("Show top processes by GPU memory", "GpuMemory Cpu")]
    // Services
    [TestCase("Which services are using the most memory?", "ServiceUsage Memory")]
    [TestCase("How busy is the Windows service host with PID 1480?", "ServiceUsage Cpu host=1480")]
    // Startup apps
    [TestCase("Show startup entry for Spotify", "StartupApps Cpu app=Spotify")]
    // Overviews and combined questions
    [TestCase("Show CPU peaks over the last hour and which apps used the most CPU today?", "History Cpu 60m + AppUsage Cpu Today")]
    public void ExactRequests_StartTheSameReadsForEveryProvider(string question, string expected)
    {
        Assert.That(Route(question, cloud: false), Is.EqualTo(expected));
        Assert.That(Route(question, cloud: true), Is.EqualTo(expected));
    }

    // App usage
    [TestCase("How much CPU did chrome.exe use yesterday?", "AppUsage Cpu Yesterday app=chrome.exe")]
    [TestCase("How much disk I/O did OneDrive use in the last 24 hours?", "AppUsage Io Last24Hours app=OneDrive")]
    // Hardware
    [TestCase("What CPU do I have?", "HardwareInfo Cpu")]
    [TestCase("How much RAM do I have?", "HardwareInfo Cpu")]
    [TestCase("What are this PC's specs?", "HardwareInfo Cpu")]
    // Network traffic
    [TestCase("How much data did Steam download since WinMon started?", "NetworkTraffic NetworkTotal app=Steam")]
    [TestCase("How much is Dropbox uploading right now?", "NetworkTraffic NetworkRate app=Dropbox")]
    // History
    [TestCase("What happened at 3:30 pm yesterday?", "History Cpu at=yesterday 15:30")]
    [TestCase("What happened from 14:00 to 14:30 today?", "History Cpu interval + History Commit interval + History DiskLatency interval + History Gpu interval")]
    [TestCase("When did memory spike in the last 6 hours?", "History Memory 360m")]
    [TestCase("How has GPU usage changed over the last 3 days?", "History Gpu 4320m")]
    [TestCase("Show GPU temperature this morning", "History GpuTemperature interval")]
    [TestCase("What was disk latency like last week?", "History DiskLatency interval")]
    // Process history
    [TestCase("What was PID 4120 doing between 10:00 and 10:15 today?", "ProcessHistory Cpu pid=4120")]
    [TestCase("What was msbuild.exe doing in the last 30 minutes?", "ProcessHistory Cpu app=msbuild.exe")]
    // Crashes
    [TestCase("Why did Outlook crash?", "AppCrashes Cpu app=Outlook")]
    [TestCase("Why does Excel keep freezing?", "AppCrashes Cpu app=Excel")]
    [TestCase("Why did PC Manager crash?", "AppCrashes Cpu app=PC Manager")]
    [TestCase("Did anything crash today?", "AppCrashes Cpu")]
    // System health
    [TestCase("Is my CPU overheating?", "SystemHealth Cpu")]
    [TestCase("Is my SSD slow?", "SystemHealth Cpu")]
    // Memory pressure and GPU memory
    [TestCase("Do I need more RAM?", "MemoryPressure Cpu")]
    [TestCase("How much memory is available?", "MemoryPressure Cpu")]
    // Services
    [TestCase("How busy is the Windows Search service?", "ServiceUsage Cpu app=Windows Search")]
    [TestCase("Show the Spooler service memory usage", "ServiceUsage Memory app=Spooler")]
    // Startup apps
    [TestCase("Which apps start with Windows?", "StartupApps Cpu")]
    [TestCase("What programs run at startup?", "StartupApps Cpu")]
    // Network reliability
    [TestCase("Is my internet slow?", "NetworkReliability Cpu")]
    [TestCase("Did my Wi-Fi drop in the last 15 minutes?", "NetworkReliability Cpu")]
    // Slowdown
    [TestCase("Why was my PC lagging at 16:20 yesterday?", "Slowdown Cpu")]
    [TestCase("Was my video call choppy in the last 20 minutes?", "Slowdown Cpu")]
    [TestCase("Why did my PC freeze at 14:05 today?", "Slowdown Cpu")]
    [TestCase("Why did my video call freeze?", "Slowdown Cpu")]
    // Overviews and combined questions
    [TestCase("Is my PC running okay?", "LivePerformance Cpu + SystemHealth Cpu")]
    [TestCase("How has my PC been running over the last 24 hours?", "History Cpu Last24Hours + AppUsage Cpu Last24Hours + AppCrashes Cpu")]
    [TestCase("What's using the most CPU and is my disk slow?", "LivePerformance Cpu + SystemHealth Cpu")]
    [TestCase("Did any apps crash today? What happened at 14:15 today?", "AppCrashes Cpu + History Cpu at=14:15")]
    [TestCase("What GPU do I have and how hot is my GPU?", "HardwareInfo Cpu + SystemHealth Cpu")]
    [TestCase("Do I need more RAM? How much VRAM am I using?", "MemoryPressure Cpu + GpuMemory Cpu")]
    public void OpenQuestions_StartReadsForLocalProvidersAndGoToCloudModels(string question, string expected)
    {
        Assert.That(Route(question, cloud: false), Is.EqualTo(expected));
        Assert.That(Route(question, cloud: true), Is.Empty);
    }

    // One part that WinMon cannot place leaves the whole question to the model.
    [TestCase("What's using the most CPU and how do I make it stop?", "")]
    // Wording without a direct route still reaches the model, which can request the read.
    [TestCase("How hot did my CPU get yesterday?", "")]
    [TestCase("Was my GPU hot in the last hour?", "")]
    [TestCase("Check packet loss on my network", "")]
    [TestCase("Why is my CPU at 100%?", "")]
    // General questions
    [TestCase("What is a good CPU temperature?", "")]
    [TestCase("What is the difference between RAM and VRAM?", "")]
    [TestCase("How do I update my graphics driver?", "")]
    [TestCase("What does svchost.exe do?", "")]
    [TestCase("Is it safe to disable startup apps?", "")]
    [TestCase("Should I buy an SSD or more RAM?", "")]
    [TestCase("What is a Windows service?", "")]
    [TestCase("What is the current price of RAM?", "")]
    [TestCase("What is the best GPU right now?", "")]
    [TestCase("Thanks, that helps", "")]
    // Near misses
    [TestCase("How do I map a network drive?", "")]
    [TestCase("Show apps using the network printer", "")]
    [TestCase("Is Internet Explorer slow?", "")]
    [TestCase("Is the network drive slow?", "")]
    [TestCase("Is my Bluetooth connection dropping?", "")]
    [TestCase("Why did my computer crash yesterday?", "")]
    [TestCase("Why did it crash?", "")]
    [TestCase("What process is using port 8080?", "")]
    [TestCase("How much memory does Windows 11 need?", "")]
    [TestCase("Show me how to disable startup apps", "")]
    [TestCase("Show me how to see which apps use the most bandwidth", "")]
    [TestCase("What is the most common cause of a crash?", "")]
    [TestCase("How do I clear my browser history?", "")]
    public void OtherQuestions_StartNoReads(string question, string expected) =>
        Assert.That(Route(question, cloud: false), Is.EqualTo(expected));

    private static string Route(string question, bool cloud) => cloud && !AiDataIntent.IsPlainDataRequest(question)
        ? "" : string.Join(" + ", AiDataIntent.IdentifyRequests(question).Select(Describe));

    private static string Describe(AiSkillRequest request)
    {
        var parts = new List<string> { request.Sources == AiDataSources.Both ? "LivePerformance, AppUsage" : request.Sources.ToString(), request.Metric.ToString() };
        if (request.Period != AiUsagePeriod.Session) parts.Add(request.Period.ToString());
        if (request.UsageDate is { } date) parts.Add(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (request.HistoryTime is { } time) parts.Add($"at={time}");
        if (request.HistoryMinutes is { } minutes) parts.Add($"{minutes}m");
        if (request.HistoryInterval) parts.Add("interval");
        if (request.Application is { } application) parts.Add($"app={application}");
        if (request.ProcessId is { } pid) parts.Add($"pid={pid}");
        if (request.ServiceHostPid is { } host) parts.Add($"host={host}");
        return string.Join(" ", parts);
    }
}
