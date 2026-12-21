using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WinMon.Diagnostics;
using WinMon.Preferences;

namespace WinMon.Tests;

/// <summary>
/// A MainWindow that skips <c>OnLoaded</c>, with stand-in styles for the chrome the test application lacks and the
/// dispatcher as the synchronization context. Dispose closes it and restores the application resources and context.
/// </summary>
internal sealed class TestMainWindow : IDisposable
{
    private readonly Dictionary<object, object?> _resources = [];
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    internal MainWindow Window { get; }

    internal TestMainWindow(bool diagnostic = true, MonitorPreferences? preferences = null,
        PreferenceStore? store = null, PerformanceRecorder? performanceRecorder = null)
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (DictionaryEntry entry in app.Resources) _resources.Add(entry.Key, entry.Value);
        foreach (var key in new[]
                 {
                     "AlwaysOnTopButton", "TitleActionButton", "ActionBarCollapseButton", "ChartModeSegment",
                     "ActionBarButton", "ActionBarLastButton", "ActivityTab", "CaptionButton", "RangeChip"
                 })
            if (!app.Resources.Contains(key))
                app.Resources[key] = new Style();
        if (!app.Resources.Contains("TitleBarButtonText")) app.Resources["TitleBarButtonText"] = new DataTemplate();
        if (!app.Resources.Contains(typeof(Button))) app.Resources[typeof(Button)] = new Style(typeof(Button));
        Window = new MainWindow(diagnostic, preferences, store, performanceRecorder);
        Window.Loaded -= Window.OnLoaded;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Window.Dispatcher));
    }

    public void Dispose()
    {
        foreach (var view in new FrameworkElement[]
                     { Window.UsageView, Window.Processes, Window.ServiceView, Window.ConnectionView })
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Window.CloseForFixture();
        var resources = Application.Current.Resources;
        foreach (var key in resources.Keys.Cast<object>().Where(key => !_resources.ContainsKey(key)).ToArray())
            resources.Remove(key);
        foreach (var (key, value) in _resources) resources[key] = value;
        SynchronizationContext.SetSynchronizationContext(_context);
    }
}
