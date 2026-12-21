using System.Text.Json;
using System.Windows;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using WinMon.Preferences;

// ReSharper disable StringLiteralTypo

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    // Windows grants or denies foreground activation for a whole run, so retrying each window only adds a second.
    private bool _foregroundDenied;

    internal Func<Window, string, CancellationToken, Task> NativeWindowCapture { get; init; } = CaptureExampleWindowAsync;

    internal Task CaptureDiagnosticWindowAsync(Window target, string path, CancellationToken cancellationToken)
    {
        return CaptureNativeGalleryImages
            ? CaptureServiceWindowAsync(target, path, cancellationToken, CaptureNativeUntilDeniedAsync)
            : CaptureWindowContentAsync(target, ContentCapturePath(path), cancellationToken);
    }

    private async Task CaptureNativeUntilDeniedAsync(Window target, string path, CancellationToken cancellationToken)
    {
        if (_foregroundDenied)
            throw new InvalidOperationException("Example window must be foreground to capture its native caption.");
        try
        {
            await NativeWindowCapture(target, path, cancellationToken);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("must be foreground", StringComparison.Ordinal))
        {
            _foregroundDenied = true;
            throw;
        }
    }

    internal static async Task CaptureServiceWindowAsync(Window window, string path,
        CancellationToken cancellationToken,
        Func<Window, string, CancellationToken, Task>? captureNative = null)
    {
        try
        {
            await (captureNative ?? CaptureExampleWindowAsync)(window, path, cancellationToken);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("must be foreground", StringComparison.Ordinal))
        {
            // Content-only QA remains useful for the controls when Windows denies foreground activation.
            // Keep it clearly separate from native-composed screenshots; never substitute it in the gallery.
            var contentPath = ContentCapturePath(path);
            await CaptureWindowContentAsync(window, contentPath, cancellationToken);
            await File.AppendAllTextAsync(Path.Combine(Path.GetDirectoryName(path)!, "content-capture-notes.txt"),
                Path.GetFileName(contentPath) + ": WPF content capture; native caption not verified.\n",
                cancellationToken);
        }
    }

    private static string ContentCapturePath(string path)
    {
        return Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "-content.png");
    }

    // Rendering the client visual directly avoids the composition clip of an occluded Window root.
    private static Task CaptureWindowContentAsync(Window window, string path, CancellationToken cancellationToken)
    {
        return CaptureVisualAsync(window.Content as FrameworkElement ?? window, path, 1, cancellationToken);
    }

    internal async Task CaptureServicesDiagnosticsAsync(string output, CancellationToken cancellationToken)
    {
        await CaptureLiveServicesAsync(output, cancellationToken);
        await CaptureServicesFixtureAsync(output, cancellationToken);
    }

    private async Task CaptureLiveServicesAsync(string output, CancellationToken cancellationToken)
    {
        var live = window.Session.Services.Frames.LastOrDefault();
        if (live is null || !live.Available || !live.Groups.Any(g => g.Host is not null))
            throw new InvalidOperationException(
                "Live SCM enumeration and process mapping did not produce service readings.");
        var catalog = await Task.Run(WindowsServices.Capture, cancellationToken);
        using var sampler = new WindowsCpuSampler();
        sampler.Sample();
        await Task.Delay(1100, cancellationToken);
        var current = sampler.Sample().Processes.Single(p => p.ProcessId == Environment.ProcessId);
        if (current.ParentProcessId <= 0) throw new InvalidOperationException("Native parent PID was not captured.");
        await File.WriteAllTextAsync(Path.Combine(output, "live-services.json"), JsonSerializer.Serialize(new
        {
            Services = catalog.Services.Count,
            MappedHosts = live.Groups.Count(g => g.Host is not null),
            SharedHosts = live.Groups.Count(g => g.Shared),
            WorkerProcesses = live.Groups.Sum(g => Math.Max(0, g.Processes.Count - 1)),
            current.ProcessId, current.ParentProcessId, current.CreationTicks,
            ServiceActionsExecuted = false
        }, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
        window.ServicesTab.IsChecked = true;
        VerifyLiveServiceCounts(live);
        window.Width = 1200;
        window.Height = 950;
        await CaptureDiagnosticWindowAsync(window, Path.Combine(output, "services-live.png"), cancellationToken);
    }

    private void VerifyLiveServiceCounts(ServiceFrame live)
    {
        var liveTotal = (uint)live.Groups.Sum(group => group.Services.Count);
        var liveRunning = (uint)live.Groups.Sum(group => group.Services.Count(service => service.State == 4));
        if (window.ServiceView.ServiceTotalValue.Text != MainWindow.CompactCount(liveTotal) ||
            window.ServiceView.ServiceRunningValue.Text != MainWindow.CompactCount(liveRunning) ||
            window.ServiceView.ServiceCounts.Visibility != Visibility.Visible ||
            window.Processes.SystemCounts.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Services tab did not show total and running service counts.");
    }

    private async Task CaptureServicesFixtureAsync(string output, CancellationToken cancellationToken)
    {
        var fixture = new MainWindow(true) { Width = 1200, Height = 950 };
        fixture.Loaded -= fixture.OnLoaded;
        fixture.Left = SystemParameters.WorkArea.Left + 20;
        fixture.Top = SystemParameters.WorkArea.Top + 20;
        try
        {
            SeedServicesScenario(fixture);
            var agentRow = PrepareServicesScenarioPins(fixture);
            await CaptureServicesScenarioThemesAsync(fixture, output, cancellationToken);
            await CaptureServicesScenarioFiltersAsync(fixture, agentRow, output, cancellationToken);
            AppLanguages.Apply("de");
            await CaptureDiagnosticWindowAsync(fixture, Path.Combine(output, "services-header-german.png"),
                cancellationToken);
            VerifyServicesScenarioToolbar(fixture.ServiceView);
            AppLanguages.Apply("en");
            await CaptureServicesScenarioHistoryAsync(fixture, output, cancellationToken);
            await CaptureServicesScenarioDialogsAsync(fixture, output, cancellationToken);
            CompleteServicesScenario(fixture);
        }
        finally
        {
            fixture.Closing -= fixture.OnClosing;
            fixture.Close();
        }

        return;
    }
}
