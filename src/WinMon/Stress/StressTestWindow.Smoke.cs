using System.Diagnostics;
using System.Windows;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Preferences;

namespace WinMon.Stress;

internal partial class StressTestWindow
{
    internal async Task RunSmokeAsync(string directory, CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        await WaitForAsync(() => Adapters.ItemsSource is not null, token);
        await CaptureSmokeAsync("stress-setup-dark", directory, token);
        ApplySmokeTheme("Light");
        await CaptureSmokeAsync("stress-setup-light", directory, token);
        ApplySmokeTheme("Dark");

        Workers.SelectedIndex = 0;
        Durations.ItemsSource = new[] { new Choice(4, FormatTime(TimeSpan.FromSeconds(4))) };
        Durations.SelectedIndex = 0;
        var cpuRun = RunOrStopAsync();
        await WaitForAsync(() => _points.Count >= 2 || cpuRun.IsCompleted, token);
        await CaptureSmokeAsync("stress-running-dark", directory, token);
        if (cpuRun.IsCompleted) throw new InvalidOperationException("The CPU workload did not enter its running state.");
        await cpuRun.WaitAsync(token);
        if (_outcome != StressOutcome.Completed || _cpuUsagePeak is null || _points.Count < 2)
            throw new InvalidOperationException($"CPU workload failed to finish with telemetry: {_outcome}.");
        ApplySmokeTheme("Light");
        await CaptureSmokeAsync("stress-results-light", directory, token);
        if (!ReferenceEquals(RunLabel.Foreground, FindResource("AccentButtonText")))
            throw new InvalidOperationException("The primary action does not use the theme's accent text brush.");

        Durations.ItemsSource = new[] { new Choice(30, FormatTime(TimeSpan.FromSeconds(30))) };
        Durations.SelectedIndex = 0;
        var stopped = RunOrStopAsync();
        await WaitForAsync(() => _elapsed.IsRunning || stopped.IsCompleted, token);
        if (stopped.IsCompleted) throw new InvalidOperationException("The workload did not reach the stop check.");
        await RunOrStopAsync();
        await stopped.WaitAsync(token);
        if (_outcome != StressOutcome.Stopped)
            throw new InvalidOperationException($"The workload did not stop on request: {_outcome}.");

        var gpuResult = Strings.StressGpuUnavailable;
        if (Adapter is not null)
        {
            Durations.ItemsSource = new[] { new Choice(4, FormatTime(TimeSpan.FromSeconds(4))) };
            Durations.SelectedIndex = 0;
            foreach (var mode in new[] { GpuMode, BothMode })
            {
                mode.IsChecked = true;
                await RunOrStopAsync().WaitAsync(token);
                if (_outcome != StressOutcome.Completed)
                    throw new InvalidOperationException($"The selected GPU workload did not complete: {_outcome}.");
                if (mode == BothMode)
                    await CaptureSmokeAsync("stress-combined-results-light", directory, token);
            }
            gpuResult = "GPU-only and combined workloads completed";
        }

        await File.WriteAllTextAsync(Path.Combine(directory, "stress-smoke.txt"),
            $"CPU workload completed with live telemetry.{Environment.NewLine}Stop terminated the workload.{Environment.NewLine}{gpuResult}",
            token);
    }

    private void ApplySmokeTheme(string theme)
    {
        ApplicationTheme.Apply(_preferences with { Theme = theme });
        Chart.InvalidateVisual();
    }

    private Task CaptureSmokeAsync(string name, string directory, CancellationToken token) =>
        WindowDiagnostics.CaptureVisualAsync((FrameworkElement)Content, Path.Combine(directory, name + ".png"), 1, token);

    private static async Task WaitForAsync(Func<bool> condition, CancellationToken token)
    {
        var start = Stopwatch.StartNew();
        while (!condition())
        {
            if (start.Elapsed >= TimeSpan.FromSeconds(12)) throw new TimeoutException("Stress test smoke timed out.");
            await Task.Delay(50, token);
        }
    }
}
