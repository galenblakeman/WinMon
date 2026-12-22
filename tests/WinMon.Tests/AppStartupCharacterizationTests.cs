using System.Diagnostics;
using MonCore.Windows.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using WinMon.Preferences;
using WinMon.Updates;
using Win32Exception = System.ComponentModel.Win32Exception;
using System.IO;

namespace WinMon.Tests;

// The window test shares Application.Current with the other STA fixtures.
[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
public sealed class AppStartupCharacterizationTests
{
    private static IEnumerable<TestCaseData> CommandLines()
    {
        yield return new TestCaseData(Array.Empty<string>(), "Monitor");
        yield return new TestCaseData(new[] { "--unknown", "--stress-test" }, "Monitor");
        yield return new TestCaseData(new[] { "--update-result", "directory", "token" }, "Monitor");
        yield return new TestCaseData(new[] { "--stress-test-worker" }, "StressWorker");
        yield return new TestCaseData(new[] { "--stress-test-worker", "1", "60", "-" }, "StressWorker");
        yield return new TestCaseData(new[] { "--profile-output", "out" }, "Profile");
        yield return new TestCaseData(new[] { "--profile-output", "out", "120", "extra" }, "Profile");
        yield return new TestCaseData(new[] { "--profile-output" }, "Monitor");
        foreach (var (commands, count, mode) in new[]
                 {
                     (new[] { "--service-action" }, 5, "ServiceAction"),
                     (new[] { "--apply-update" }, 3, "ApplyUpdate"),
                     (new[] { "--services-smoke-output", "--usage-smoke-output", "--capture-smoke-output", "--connections-smoke-output" },
                         2, "ServicesDiagnostic"),
                     (new[]
                     {
                         "--smoke-output", "--feature-smoke-output", "--snapshot-smoke-output", "--search-smoke-output",
                         "--compact-smoke-output", "--examples-output", "--chart-smoke-output", "--gauges-smoke-output",
                         "--pop-out-smoke-output"
                     }, 2, "DashboardDiagnostic"),
                     (new[] { "--stress-smoke-output" }, 2, "StressDiagnostic"),
                     (new[] { "--network-speed-smoke-output", "--memory-speed-smoke-output", "--disk-speed-smoke-output" },
                         2, "BenchmarkDiagnostic"),
                     (new[] { "--performance-tests" }, 1, "PerformanceTests"),
                     (new[] { "--stress-test" }, 1, "Stress"),
                     (new[] { "--network-speed-test" }, 1, "NetworkSpeed"),
                     (new[] { "--memory-speed-test" }, 1, "MemorySpeed"),
                     (new[] { "--disk-speed-test" }, 1, "DiskSpeed"),
                     (new[] { "--install-network-service" }, 1, "InstallNetwork"),
                     (new[] { "--install-sensor-service" }, 1, "InstallSensors"),
                     (new[] { "--install-collection-service" }, 1, "InstallCollection"),
                     (new[] { "--uninstall-services" }, 1, "UninstallServices"),
                     (new[] { "--uninstall-services-and-history" }, 1, "UninstallServicesAndHistory")
                 })
        foreach (var command in commands)
        {
            string[] args = [command, .. Enumerable.Repeat("fixture", count - 1)];
            yield return new TestCaseData(args, mode).SetName($"Recognizes_{command[2..]}");
            yield return new TestCaseData(args[..^1], "Monitor").SetName($"Rejects_short_{command[2..]}");
            yield return new TestCaseData((string[])[.. args, "extra"], "Monitor").SetName(
                $"Rejects_long_{command[2..]}");
        }
    }

    [TestCaseSource(nameof(CommandLines))]
    public void StartupRecognizesOnlyTheSupportedCommandShapes(string[] args, string expected)
    {
        Assert.That(App.GetStartupMode(args).ToString(), Is.EqualTo(expected));
    }

    [TestCase("InstallNetwork", 1618)]
    [TestCase("UninstallServices", 1618)]
    [TestCase("UninstallServicesAndHistory", 1618)]
    [TestCase("InstallSensors", 1618)]
    [TestCase("InstallCollection", 1618)]
    [TestCase("Monitor", 0)]
    public void UpdateInProgressReturnsTheOriginalExitCode(string kind, int expected)
    {
        Assert.That(App.BusyMonitorExitCode(Enum.Parse<StartupMode>(kind)), Is.EqualTo(expected));
    }

    [TestCase("Monitor", false)]
    [TestCase("ServicesDiagnostic", true)]
    [TestCase("DashboardDiagnostic", true)]
    [TestCase("Profile", true)]
    [TestCase("StressDiagnostic", true)]
    [TestCase("BenchmarkDiagnostic", true)]
    public void DiagnosticRoutingKeepsItsOwnLaunchPath(string kind, bool expected)
    {
        var mode = Enum.Parse<StartupMode>(kind);
        Assert.That(App.IsDiagnosticMode(mode), Is.EqualTo(expected));
        Assert.That(App.TryGetTool(mode, out _, out _), Is.False);
    }

    [TestCase("PerformanceTests", "", "StressTestView")]
    [TestCase("Stress", ".Stress", "StressTestView")]
    [TestCase("NetworkSpeed", ".Network", "SpeedTestView")]
    [TestCase("MemorySpeed", ".Memory", "MemorySpeedTestView")]
    [TestCase("DiskSpeed", ".Disk", "DiskSpeedTestView")]
    public void PerformanceToolsShareAWindowAndActivateTheRequestedPage(string kind, string activationSuffix,
        string pageName)
    {
        var mode = Enum.Parse<StartupMode>(kind);
        Assert.That(App.TryGetTool(mode, out var mutex, out var activation), Is.True);
        Assert.That(mutex, Is.EqualTo(@"Local\WinMon.PerformanceTests"));
        Assert.That(activation, Is.EqualTo(@"Local\WinMon.PerformanceTests.Show" + activationSuffix));
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var added = BenchmarkWindowWorkflowTests.AddNavigationStyles(app);
        if (!app.Resources.Contains("ChartModeSegment"))
        {
            app.Resources["ChartModeSegment"] = new Style(typeof(RadioButton));
            added.Add("ChartModeSegment");
        }

        try
        {
            var window = App.CreateToolWindow(mode, new MonitorPreferences());
            try
            {
                Assert.That(window.PageContent.Content.GetType().Name, Is.EqualTo(pageName));
                Assert.That(window.IsVisible, Is.False);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            foreach (var key in added) app.Resources.Remove(key);
        }
    }

    [TestCase("stop", "42", "6")]
    [TestCase("start", "42", "6")]
    [TestCase("restart", "42", "6")]
    public async Task ServiceCommandPassesTheExactLifetimeToItsExecutor(string verb, string pid, string start)
    {
        var calls = new List<(string Name, string Verb, int Pid, long Start)>();
        var result = await App.RunServiceActionAsync(verb, "fixture", pid, start, (name, action, id, time) =>
        {
            calls.Add((name, action, id, time));
            return Task.CompletedTask;
        });
        Assert.That(result, Is.Zero);
        Assert.That(calls, Is.EqualTo(new[] { ("fixture", verb, 42, 6L) }));
    }

    [TestCase("other", "42", "6")]
    [TestCase("stop", "+42", "6")]
    [TestCase("stop", "42", " 6")]
    public async Task InvalidServiceCommandDoesNotCallTheExecutor(string verb, string pid, string start)
    {
        var result = await App.RunServiceActionAsync(verb, "fixture", pid, start, (_, _, _, _) =>
            throw new AssertionException("Invalid arguments reached the service executor."));
        Assert.That(result, Is.EqualTo(87));
    }

    [Test]
    public async Task ServiceCommandPreservesWin32AndRejectedLifetimeExitCodes()
    {
        var accessDenied = await App.RunServiceActionAsync("stop", "fixture", "42", "6",
            (_, _, _, _) => throw new Win32Exception(5));
        var rejected = await App.RunServiceActionAsync("stop", "fixture", "42", "6",
            (_, _, _, _) => throw new InvalidOperationException("Fixture changed"));
        Assert.That(accessDenied, Is.EqualTo(5));
        Assert.That(rejected, Is.EqualTo(1237));
    }

    [TestCase("worker", 87)]
    [TestCase("service", 87)]
    [TestCase("update", 1)]
    [Category("Integration")]
    public async Task ProductStartupExitsInvalidCommandsBeforeOpeningAWindow(string command, int expected)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        // These commands fail on purpose, so their log goes to a folder of the test's own.
        var logs = Path.Combine(Path.GetTempPath(), $"winmon-test-logs-{Guid.NewGuid():N}");
        start.Environment[DiagnosticLog.TestFolderVariable] = logs;
        var testAssembly = typeof(AppStartupCharacterizationTests).Assembly.Location;
        foreach (var arg in new[]
                 {
                     "exec", "--runtimeconfig", Path.ChangeExtension(testAssembly, ".runtimeconfig.json"),
                     "--depsfile", Path.ChangeExtension(testAssembly, ".deps.json"), typeof(App).Assembly.Location
                 })
            start.ArgumentList.Add(arg);
        string[] args = command switch
        {
            "worker" => ["--stress-test-worker"],
            "service" => ["--service-action", "stop", "fixture", "invalid", "0"],
            _ => ["--apply-update", Path.Combine(Path.GetTempPath(), $"unused-winmon-{Guid.NewGuid():N}"), "invalid"]
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Startup fixture did not start.");
        var error = child.StandardError.ReadToEndAsync();
        var output = child.StandardOutput.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await child.WaitForExitAsync(deadline.Token);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(true);
                await child.WaitForExitAsync();
            }
        }

        Assert.That(child.ExitCode, Is.EqualTo(expected), await error + await output);
        try
        {
            // Elevated helpers ignore the test folder to avoid writing to a user-controlled path.
            // The rejected update folder is the error that used to land in the user's log.
            if (command == "update" && !LogDirectories.IsElevated)
            {
                var log = File.ReadAllText(Path.Combine(logs, "winmon.log"));
                if (UpdatePolicy.GitHubUpdatesEnabled)
                    Assert.That(log, Does.Contain("WinMon updater"));
                else
                    Assert.That(log, Does.Not.Contain("WinMon updater"));
            }
        }
        finally
        {
            if (Directory.Exists(logs)) Directory.Delete(logs, true);
        }
    }
}
