using System.Diagnostics;
using System.Reflection;
using System.Windows.Threading;
using NUnit.Framework;
using WinMon.Diagnostics;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    private const BindingFlags LifecycleMembers = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestCase(false)]
    [TestCase(true)]
    public void WindowPerformanceFolderUsesTheResolvedPathAndSuppressesErrorsDuringClose(bool failDuringClose)
    {
        var folder = Path.Combine(_directory, "owned performance logs");
        var recorder = new PerformanceRecorder(TimeSpan.FromSeconds(1), () => folder);
        using var ui = new UpdateUi(_directory, true, recorder);
        var requested = new TaskCompletionSource<ProcessStartInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Window.ShowPerformanceFolder = start =>
        {
            requested.TrySetResult(start);
            if (!failDuringClose) return;
            ui.Window.IsClosing = true;
            throw new IOException("Owned shell rejection");
        };
        typeof(MainWindow).GetMethod("OpenPerformanceLogsFolder", LifecycleMembers)!
            .CreateDelegate<Action>(ui.Window)();
        TestDispatcher.Run(() => requested.Task);
        TestDispatcher.Run(() => ui.Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task);
        var start = requested.Task.Result;
        Assert.That(start.FileName, Is.EqualTo(folder));
        Assert.That(start.UseShellExecute, Is.True);
        Assert.That(ui.Window.IsClosing, Is.EqualTo(failDuringClose));
    }

    [Test]
    public void WindowCpuTemperatureRestoreAndPreferenceChangeUseTheOwnedClient()
    {
        using var ui = new UpdateUi(_directory, true);
        typeof(MainWindow).GetMethod("InitializeCpuTemperatureMonitoring", LifecycleMembers)!
            .CreateDelegate<Action>(ui.Window)();
        var field = ui.Field("_cpuTemperature");
        Assert.That(field.GetValue(ui.Window), Is.Null);
        var change = typeof(MainWindow).GetMethod("ChangeCpuTemperatureMonitoringAsync", LifecycleMembers)!
            .CreateDelegate<Func<bool, CancellationToken, Task<SensorMonitoringChangeResult>>>(ui.Window);
        var unavailable = change(true, default);
        TestDispatcher.Run(() => unavailable);
        Assert.That(unavailable.Result.State, Is.EqualTo(SensorSetupBroker.Supported
            ? SensorMonitoringState.SetupUnavailable
            : SensorMonitoringState.StoreUnavailable));

        var restores = 0;
        var client = new CpuTemperatureClient(_ =>
            {
                restores++;
                throw new IOException("Owned sensor service unavailable");
            }, (_, _, _) => throw new AssertionException("Startup must not ask to install the sensor service."),
            () => false, delay: (_, token) => Task.Delay(Timeout.Infinite, token));
        field.SetValue(ui.Window, client);
        ui.Window.Preferences = ui.Window.Preferences with { CpuTemperatureMonitoringEnabled = true };
        try
        {
            var restore = typeof(MainWindow).GetMethod("StartCpuTemperatureRestore", LifecycleMembers)!
                .CreateDelegate<Func<CpuTemperatureClient, Task>>(ui.Window);
            TestDispatcher.Run(() => restore(client));
            Assert.That(restores, Is.EqualTo(1));
            var disabled = change(false, default);
            TestDispatcher.Run(() => disabled);
            Assert.That(disabled.Result.Success, Is.True);
            Assert.That(ui.Window.Preferences.CpuTemperatureMonitoringEnabled, Is.False);
            var saved = new PreferenceStore(Path.Combine(_directory, "settings.json")).LoadAsync();
            TestDispatcher.Run(() => saved);
            Assert.That(saved.Result.CpuTemperatureMonitoringEnabled, Is.False);
        }
        finally
        {
            field.SetValue(ui.Window, null);
            TestDispatcher.Run(() => client.DisposeAsync().AsTask());
        }
    }
}