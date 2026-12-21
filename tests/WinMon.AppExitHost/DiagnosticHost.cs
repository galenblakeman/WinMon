using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using WinMon.Preferences;

namespace WinMon.AppExitHost;

internal static class DiagnosticHost
{
    private static readonly HashSet<string> Modes = new(StringComparer.Ordinal)
    {
        "gauges", "charts", "examples", "compact", "search", "snapshots",
        "features", "full", "all", "services", "recover", "locked"
    };

    internal static int Run(string mode, string root)
    {
        if (!Modes.Contains(mode)) return 64;
        root = Path.GetFullPath(root);
        if (!root.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(root).StartsWith("WinMon.DiagnosticsHost-", StringComparison.Ordinal)) return 64;
        Directory.CreateDirectory(root);
        var output = Path.Combine(root, "output");
        File.WriteAllText(output, "owned output obstruction");
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        var events = new List<string>();
        using var trace = new HostTrace(mode, output, events);
        Trace.Listeners.Add(trace);
        var app = new DiagnosticOnlyApp(mode, root, output, events)
            { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // Match the existing owned-window fixtures; no native or rendered appearance is under test.
        foreach (var key in new[]
                 {
                     "AlwaysOnTopButton", "TitleActionButton", "ActionBarCollapseButton", "ChartModeSegment",
                     "ActionBarButton", "ActionBarLastButton", "ActivityTab", "CaptionButton", "RangeChip"
                 })
            app.Resources[key] = new Style();
        app.Resources["TitleBarButtonText"] = new DataTemplate();
        app.Resources[typeof(Button)] = new Style(typeof(Button));
        var runCode = app.Run();
        Trace.Listeners.Remove(trace);
        WriteReport(mode, root, output, app, runCode, events, trace.Original);
        return runCode;
    }

    private static void WriteReport(string mode, string root, string output, DiagnosticOnlyApp app, int runCode,
        List<string> events, Exception? originalError)
    {
        var task = app.Operation;
        var failurePath = Path.Combine(output, "failure.txt");
        var taskError = task?.Exception?.GetBaseException();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Mode = mode, RunCode = runCode,
            Environment.ProcessId,
            AppPath = typeof(App).Assembly.Location,
            AppMvid = typeof(App).Module.ModuleVersionId,
            Events = events, OperationCompleted = task?.IsCompleted ?? false,
            OperationSucceeded = task?.IsCompletedSuccessfully ?? false,
            ErrorType = taskError?.GetType().FullName,
            TraceErrorType = originalError?.GetType().FullName,
            SameError = ReferenceEquals(taskError, originalError),
            app.WindowClosed, RemainingWindows = app.Windows.Count,
            app.SamplingStarted, ProductStartupSkipped = true,
            Failure = ReadIfPresent(failurePath),
            OriginalError = originalError?.ToString(),
            Obstruction = ReadIfPresent(output),
            LogAttached = app.HasDiagnosticLogForFixture,
            InstanceOwned = app.OwnsInstanceForFixture,
            ActivationAttached = app.HasActivationForFixture,
            SettingsWritten = File.Exists(Path.Combine(root, "settings.json"))
        }));
    }

    private static string? ReadIfPresent(string path)
    {
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private sealed class DiagnosticOnlyApp(string mode, string root, string output, List<string> events)
        : App
    {
        internal Task? Operation { get; private set; }
        internal bool WindowClosed { get; private set; }
        internal bool SamplingStarted { get; private set; }
        private MainWindow? _window;

        protected override void OnStartup(StartupEventArgs e)
        {
            // Never call product startup: it owns real logging, activation, mutexes and sampling.
            events.Add("host.startup");
            _window = new MainWindow(true, preferenceStore: new PreferenceStore(Path.Combine(root, "settings.json")));
            _window.Loaded -= _window.OnLoaded;
            _window.Closed += (_, _) =>
            {
                WindowClosed = true;
                events.Add("window.closed");
            };
            var selected = mode is "recover" or "locked" ? "features" : mode;
            Operation = mode == "services"
                ? RunServicesDiagnosticsAsync(_window, output, "--services-smoke-output")
                : RunDiagnosticsAsync(_window, output, RunsMode(selected, "features"), RunsMode(selected, "snapshots"),
                    RunsMode(selected, "search"), RunsMode(selected, "compact"), RunsMode(selected, "examples"),
                    RunsMode(selected, "charts"), RunsMode(selected, "gauges"));
        }

        private static bool RunsMode(string selected, string candidate)
        {
            return selected == candidate || selected == "all";
        }

        protected override void OnExit(ExitEventArgs e)
        {
            SamplingStarted = _window?.SamplingTask is not null;
            events.Add("app.exit:" + e.ApplicationExitCode);
            base.OnExit(e);
        }
    }

    private sealed class HostTrace(string mode, string output, List<string> events) : TraceListener
    {
        internal Exception? Original { get; private set; }
        private FileStream? _locked;

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
        }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType,
            int id, string? format, params object?[]? args)
        {
            if (format != "WinMon diagnostic validation failed: {0}") return;
            Original = (Exception)args![0]!;
            events.Add("diagnostic.error");
            if (mode is not ("recover" or "locked")) return;
            // Deterministically model a filesystem obstruction removed before error reporting retries.
            File.Move(output, output + ".sentinel");
            Directory.CreateDirectory(output);
            if (mode != "locked") return;
            var path = Path.Combine(output, "failure.txt");
            File.WriteAllText(path, "owned failure report sentinel");
            _locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _locked?.Dispose();
            base.Dispose(disposing);
        }
    }
}
