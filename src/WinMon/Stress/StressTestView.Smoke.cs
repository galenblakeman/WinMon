using System.Diagnostics;
using System.Windows;
using MonCore.Windows.Monitoring;
using WinMon.Controls;
using WinMon.Diagnostics;
using WinMon.Preferences;

namespace WinMon.Stress;

internal partial class StressTestView
{
    internal async Task RunSmokeAsync(string directory, CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        await CaptureSetupSmokeAsync(directory, token);
        const int cpuSeconds = 9;
        var measurement = TimeSpan.FromSeconds(cpuSeconds) - StressWorker.RampDuration(cpuSeconds);
        await VerifyCompletedCpuSmokeAsync(cpuSeconds, measurement, directory, token);
        await VerifyStoppedCpuSmokeAsync(token);
        await VerifyPartialCpuSmokeAsync(cpuSeconds, measurement, token);
        await CaptureGpuSequenceSmokeAsync(directory, token);
        var gpuResults = await VerifyAvailableGpuModesAsync(directory, token);

        await File.WriteAllTextAsync(Path.Combine(directory, "stress-smoke.txt"),
            string.Join(Environment.NewLine, new[]
            {
                "CPU workload reached at least 90% after ramp-up and completed.",
                "Stop terminated the workload."
            }.Concat(gpuResults)),
            token);
    }

    private async Task CaptureSetupSmokeAsync(string directory, CancellationToken token)
    {
        await WaitForAsync(() => Adapters.ItemsSource is not null, token);
        var defaultMode = Adapter is null ? CpuMode : BothMode;
        if (defaultMode.IsChecked != true || CopyButton.IsEnabled)
            throw new InvalidOperationException("The initial workload or Copy result state was incorrect.");
        await CaptureSmokeAsync("stress-setup-dark", directory, token);
        ApplySmokeTheme("Light");
        await CaptureSmokeAsync("stress-setup-light", directory, token);
        ApplySmokeTheme("Dark");
        CpuMode.IsChecked = true;
        CheckCpuTemperatureHold();
        await CaptureTemperatureChartSmokeAsync(directory, token);
    }

    private void SelectSmokeDuration(int seconds)
    {
        Durations.ItemsSource = new[] { new Choice(seconds, FormatTime(TimeSpan.FromSeconds(seconds))) };
        Durations.SelectedIndex = 0;
    }

    private async Task VerifyCompletedCpuSmokeAsync(int cpuSeconds, TimeSpan measurement, string directory,
        CancellationToken token)
    {
        SelectSmokeDuration(cpuSeconds);
        var cpuRun = RunOrStopAsync();
        await WaitForAsync(() => _points.Count >= 2 || cpuRun.IsCompleted, token);
        if (!CpuPreviewPanel.IsVisible || GpuPreviewPanel.IsVisible)
            throw new InvalidOperationException("CPU mode did not show its processor preview.");
        await CaptureSmokeAsync("stress-running-dark", directory, token);
        if (cpuRun.IsCompleted)
            throw new InvalidOperationException("The CPU workload did not enter its running state.");
        await cpuRun.WaitAsync(token);
        VerifyCompletedCpuTelemetry(cpuSeconds, measurement);
        var cpuPreview = ProcessorPreview.ItemsSource;
        await Task.Delay(TimeSpan.FromSeconds(1.1), token);
        if (!ReferenceEquals(cpuPreview, ProcessorPreview.ItemsSource))
            throw new InvalidOperationException("The CPU preview continued updating after the run ended.");
        ApplySmokeTheme("Light");
        await CaptureSmokeAsync("stress-results-light", directory, token);
        if (!ReferenceEquals(RunLabel.Foreground, FindResource("AccentButtonText")))
            throw new InvalidOperationException("The primary action does not use the theme's accent text brush.");
    }

    private void VerifyCompletedCpuTelemetry(int cpuSeconds, TimeSpan measurement)
    {
        if (_outcome != StressOutcome.Completed || !_points.Any(point =>
                point.Seconds > StressWorker.RampDuration(cpuSeconds).TotalSeconds && point.Cpu >= 90))
            throw new InvalidOperationException($"CPU workload failed to finish with telemetry: {_outcome}.");
        VerifyCompletedCpuScore(measurement);
    }

    private void VerifyCompletedCpuScore(TimeSpan measurement)
    {
        if (_resultWork is not { CpuIterations: > 0, GpuPixels: 0 } completed ||
            Math.Abs(completed.MeasurementTicks - measurement.Ticks) > 1 ||
            !CpuThroughput.IsVisible || GpuThroughput.IsVisible)
            throw new InvalidOperationException("The completed CPU score did not use the full post-ramp interval.");
        VerifyCompletedCpuCopy();
    }

    private void VerifyCompletedCpuCopy()
    {
        if (!CopyButton.IsEnabled || _resultText is not { } cpuResult ||
            !cpuResult.Contains(CpuThroughput.Text, StringComparison.Ordinal))
            throw new InvalidOperationException("The copied CPU score did not include its measured throughput.");
        if (!cpuResult.StartsWith($"WinMon {AppInfo.Version} - {Strings.StressTitle}{Environment.NewLine}",
                StringComparison.Ordinal))
            throw new InvalidOperationException(
                "The copied stress result must start with the WinMon version and tool title.");
    }

    private async Task VerifyStoppedCpuSmokeAsync(CancellationToken token)
    {
        SelectSmokeDuration(30);
        var stopped = RunOrStopAsync();
        await WaitForAsync(() => _elapsed.IsRunning || stopped.IsCompleted, token);
        if (stopped.IsCompleted || CopyButton.IsEnabled || _resultText is not null)
            throw new InvalidOperationException(
                "The rerun did not reach the stop check with the previous result cleared.");
        await RunOrStopAsync();
        await stopped.WaitAsync(token);
        if (_outcome != StressOutcome.Stopped)
            throw new InvalidOperationException($"The workload did not stop on request: {_outcome}.");
        if (ThroughputHeader.IsVisible)
            throw new InvalidOperationException("The run showed a score before the measurement interval started.");
    }

    private async Task VerifyPartialCpuSmokeAsync(int cpuSeconds, TimeSpan measurement, CancellationToken token)
    {
        SelectSmokeDuration(cpuSeconds);
        var partial = RunOrStopAsync();
        await WaitForAsync(() => _elapsed.Elapsed >= StressWorker.RampDuration(cpuSeconds) + TimeSpan.FromSeconds(1) ||
                                 partial.IsCompleted, token);
        await RunOrStopAsync();
        await partial.WaitAsync(token);
        VerifyPartialCpuResult(measurement);
    }

    private void VerifyPartialCpuResult(TimeSpan measurement)
    {
        if (_outcome != StressOutcome.Stopped || _resultWork is not { CpuIterations: > 0 } partialWork ||
            partialWork.MeasurementTicks >= measurement.Ticks ||
            ThroughputHeader.Text != Strings.Format(Strings.StressPartialThroughput, StressWork.Version) ||
            !CopyButton.IsEnabled || _resultText is not { } partialResult ||
            !partialResult.Contains(ThroughputHeader.Text, StringComparison.Ordinal))
            throw new InvalidOperationException("The interrupted CPU run did not report partial throughput.");
    }

    private async Task<IReadOnlyList<string>> VerifyAvailableGpuModesAsync(string directory, CancellationToken token)
    {
        if (Adapter is not { } selected)
            return ["Sustained GPU load was not measured. No compatible hardware adapter was available."];

        const int gpuSeconds = 16;
        SelectSmokeDuration(gpuSeconds);
        var gpu = await VerifyGpuModeAsync(selected, combined: false, gpuSeconds, directory, token);
        var combined = await VerifyGpuModeAsync(selected, combined: true, gpuSeconds, directory, token);
        return [gpu, combined];
    }

    private async Task<string> VerifyGpuModeAsync(WindowsGpuDevice selected, bool combined, int gpuSeconds,
        string directory, CancellationToken token)
    {
        var mode = combined ? BothMode : GpuMode;
        mode.IsChecked = true;
        if (CpuPreviewPanel.IsVisible || !GpuPreviewPanel.IsVisible)
            throw new InvalidOperationException("GPU mode did not show its workload preview.");
        if (combined) ApplySmokeTheme("Dark");
        var gpuRun = RunOrStopAsync();
        await VerifyGpuPreviewAsync(selected, gpuRun, token);
        await CaptureSmokeAsync(combined ? "stress-combined-running-dark" : "stress-gpu-running-light", directory, token);
        await gpuRun.WaitAsync(token);
        VerifyCompletedGpuResult(selected, combined);
        return await ReportSustainedGpuLoadAsync($"{mode.Content}: {selected.Name}", gpuSeconds, directory, token);
    }

    private async Task VerifyGpuPreviewAsync(WindowsGpuDevice selected, Task gpuRun, CancellationToken token)
    {
        await WaitForAsync(() => GpuPreview.Source is not null || gpuRun.IsCompleted, token);
        if (GpuPreview.Source is not { } preview)
            throw new InvalidOperationException($"The preview did not render on {selected.Name}.");
        await WaitForAsync(() => !ReferenceEquals(GpuPreview.Source, preview) || gpuRun.IsCompleted, token);
        if (gpuRun.IsCompleted)
            throw new InvalidOperationException($"The preview did not update on {selected.Name}.");
    }

    private void VerifyCompletedGpuResult(WindowsGpuDevice selected, bool combined)
    {
        if (_outcome != StressOutcome.Completed)
            throw new InvalidOperationException($"The selected GPU workload did not complete: {_outcome}.");
        VerifyCompletedGpuThroughput(selected.Name, combined);
        VerifyCompletedGpuPhases();
        if (GpuPreview.Source is null || PreviewPlaceholder.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("The completed run did not retain the last preview frame.");
    }

    private void VerifyCompletedGpuThroughput(string adapter, bool combined)
    {
        if (_resultWork is not { GpuPixels: > 0 } || !GpuThroughput.IsVisible ||
            combined != CpuThroughput.IsVisible)
            throw new InvalidOperationException(
                $"The completed run did not show the expected throughput on {adapter}.");
    }

    private void VerifyCompletedGpuPhases()
    {
        if (_resultWork?.Phases is not { Length: 3 } phases ||
            phases.Any(phase => phase.MeasurementTicks <= 0 || phase.Pixels <= 0))
            throw new InvalidOperationException("The automatic GPU run did not measure all three phases.");
    }

    private async Task<string> ReportSustainedGpuLoadAsync(string workload, int gpuSeconds, string directory,
        CancellationToken token)
    {
        // Ignore startup and shutdown intervals. Use only the selected adapter's 3D samples from the worker PID.
        var samples = _points.Where(point => point.Seconds >= 5 && point.Seconds <= gpuSeconds - 1).ToArray();
        var measured = samples.Select(point => point.WorkerGpu).OfType<double>().ToArray();
        var sustained = measured.Count(percent => percent >= 85);
        var summary = $"{workload}, {sustained}/{samples.Length} samples at or above 85% " +
                      $"worker 3D utilization ({measured.Length} available" +
                      (measured.Length == 0 ? ")." : $", {measured.Average():F1}% mean, {measured.Min():F1}% min).");
        await File.AppendAllLinesAsync(Path.Combine(directory, "stress-gpu-load.txt"), [summary], token);
        if (samples.Length < 8 || sustained < samples.Length * 0.8)
            throw new InvalidOperationException($"Sustained GPU load check failed. {summary}");
        return summary;
    }

    private async Task CaptureGpuSequenceSmokeAsync(string directory, CancellationToken token)
    {
        // Exercise configuration and results on verification hosts without a hardware adapter.
        var devices = ((IEnumerable<WindowsGpuDevice>)Adapters.ItemsSource).ToArray();
        SetAdapters([new WindowsGpuDevice("smoke", "GPU sequence preview", "smoke/0")]);
        GpuMode.IsChecked = true;
        GpuAdvanced.IsExpanded = true;
        GpuWorkloads.SelectedIndex = 0;
        await CaptureSmokeAsync("stress-gpu-options-light", directory, token);
        GpuPhaseLabel.Text = PhaseName(WindowsStressPhase.Geometry);
        var ticks = TimeSpan.TicksPerSecond * 5;
        var work = new StressWork(ticks * 3, 0, 6_000_000_000)
        {
            TextureBytes = 64 * 1024 * 1024,
            Phases = [new(WindowsStressPhase.Shader, ticks, 1_000_000_000),
                new(WindowsStressPhase.Geometry, ticks, 2_000_000_000),
                new(WindowsStressPhase.Texture, ticks, 3_000_000_000)]
        };
        PublishResult(null, StressOutcome.Completed, work);
        VerifyCompletedGpuThroughput("GPU sequence preview", combined: false);
        VerifyCompletedGpuPhases();
        if (!GpuThroughput.Text.Contains(Strings.Format(Strings.MiB, 64d), StringComparison.Ordinal))
            throw new InvalidOperationException("The texture result did not format its memory size.");
        if (_resultText is null || !work.Phases.All(phase =>
                _resultText.Contains(PhaseName(phase.Phase), StringComparison.Ordinal)))
            throw new InvalidOperationException("Copied GPU results omitted a phase.");
        await CaptureSmokeAsync("stress-gpu-phases-light", directory, token);
        ApplySmokeTheme("Dark");
        await CaptureSmokeAsync("stress-gpu-phases-dark", directory, token);
        GpuWorkloads.SelectedIndex = 2;
        if (_resultText is not null || GpuPhaseLabel.Text != Strings.StressGpuGeometry)
            throw new InvalidOperationException("Changing the GPU workload did not reset the result.");
        GpuWorkloads.SelectedIndex = 0;
        GpuAdvanced.IsExpanded = false;
        SetAdapters(devices);
        ApplySmokeTheme("Light");
    }

    private void CheckCpuTemperatureHold()
    {
        using var run = new CancellationTokenSource();
        _run = run;
        _elapsed.Start();
        try
        {
            VerifyHeldCpuTemperatureReadings();
            VerifyHeldCpuTemperatureSafety(run);
        }
        finally
        {
            _run = null;
            _cpuLimit = null;
            ClearResult();
            UpdateReadings(null, null, null, null);
            RunButton.IsEnabled = true;
            SetStatus(Strings.StressReady);
        }
    }

    private void VerifyHeldCpuTemperatureReadings()
    {
        UpdateReadings(90, null, null, null, cpuTemperatureForDisplay: 70);
        if (_points[^1].CpuTemperature != 70 || CpuTemperature.Text != Temperature(70) || _cpuPeak is not null)
            throw new InvalidOperationException("A held CPU reading should appear in the chart and live readout only.");

        UpdateReadings(90, null, null, null);
        if (_points[^1].CpuTemperature is not null)
            throw new InvalidOperationException("An expired CPU reading should leave a chart gap.");
    }

    private static void VerifyHeldCpuTemperatureSafety(CancellationTokenSource run)
    {
        using var safety = new StressSafety(run, 90, null, Stopwatch.GetTimestamp());
        safety.Observe(Stopwatch.GetTimestamp(), null, null);
        if (safety.Reason != StressOutcome.SensorLost || !run.IsCancellationRequested)
            throw new InvalidOperationException("A held CPU reading should not satisfy an active stop limit.");
    }

    private async Task CaptureTemperatureChartSmokeAsync(string directory, CancellationToken token)
    {
        // Exercise both temperature traces and the limits even on hosts without thermal sensors.
        Chart.Seconds = 45;
        Chart.CpuLimit = 95;
        Chart.GpuLimit = 85;
        for (var second = 0; second <= 45; second++)
        {
            var elapsed = Math.Min(second / 5d, 1);
            var warmup = 1 - Math.Exp(-second / 12d);
            _points.Add(new StressPoint(second, 20 + 80 * elapsed, 10 + 88 * elapsed, null,
                second is >= 20 and <= 25 ? null : 38 + 41 * warmup,
                32 + 40 * warmup));
        }

        ChartPlaceholder.Visibility = Visibility.Collapsed;
        Chart.TemperatureUnit = TemperatureUnit.Celsius;
        Chart.InvalidateVisual();
        await WindowDiagnostics.CaptureVisualAsync(Chart, Path.Combine(directory, "stress-temperature-celsius.png"), 1,
            token);

        ApplySmokeTheme("Light");
        Chart.TemperatureUnit = TemperatureUnit.Fahrenheit;
        Chart.GpuLimit = Chart.CpuLimit;
        Chart.InvalidateVisual();
        await WindowDiagnostics.CaptureVisualAsync(Chart, Path.Combine(directory, "stress-temperature-fahrenheit.png"),
            1, token);

        Chart.TemperatureUnit = _preferences.TemperatureUnit;
        ClearResult();
        ApplySmokeTheme("Dark");
    }

    private void ApplySmokeTheme(string theme)
    {
        ApplicationTheme.Apply(_preferences with { Theme = theme });
        Chart.InvalidateVisual();
    }

    private Task CaptureSmokeAsync(string name, string directory, CancellationToken token)
    {
        return WindowDiagnostics.CaptureVisualAsync((FrameworkElement)Window.GetWindow(this).Content,
            Path.Combine(directory, name + ".png"), 1, token);
    }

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
