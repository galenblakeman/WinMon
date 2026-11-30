using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;

namespace WinMon.Controls;

internal partial class StressTestWindow : Window
{
    private CancellationTokenSource? _run;
    private bool _closed;

    internal StressTestWindow()
    {
        InitializeComponent();
        Workers.ItemsSource = Enumerable.Range(1, Environment.ProcessorCount);
        Workers.SelectedIndex = 0;
        Duration.ItemsSource = new[] { 10, 30, 60, 120, 300 };
        Duration.SelectedIndex = 0;
        WindowTheme.Attach(this);
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (_run is not null || Workers.SelectedItem is not int workers || Duration.SelectedItem is not int seconds)
            return;

        using var run = new CancellationTokenSource();
        _run = run;
        SetRunning(true);
        SetStatus(Strings.StressTestRunning);
        var start = Stopwatch.GetTimestamp();
        var duration = TimeSpan.FromSeconds(seconds);
        var tasks = new List<Task>(workers);
        try
        {
            for (var worker = 0; worker < workers; worker++)
            {
                tasks.Add(Task.Factory.StartNew(() =>
                {
                    while (!run.IsCancellationRequested && Stopwatch.GetElapsedTime(start) < duration)
                        Thread.SpinWait(2048);
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
            }
            await Task.WhenAll(tasks);
            if (!_closed) SetStatus(run.IsCancellationRequested ? Strings.StressTestStopped : Strings.StressTestCompleted);
        }
        catch (Exception error)
        {
            run.Cancel();
            await Task.WhenAll(tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing |
                                                   ConfigureAwaitOptions.ContinueOnCapturedContext);
            Trace.TraceError("WinMon CPU stress test failed: {0}", error);
            if (!_closed) SetStatus(Strings.StressTestFailed);
        }
        finally
        {
            _run = null;
            if (!_closed) SetRunning(false);
        }
    }

    internal void Stop() => _run?.Cancel();

    private void SetRunning(bool running)
    {
        var restoreStartFocus = !running && StopButton.IsKeyboardFocused;
        Workers.IsEnabled = Duration.IsEnabled = StartButton.IsEnabled = !running;
        StopButton.IsEnabled = running;
        if (running) StopButton.Focus();
        else if (restoreStartFocus) StartButton.Focus();
    }

    private void SetStatus(string text)
    {
        Status.Text = text;
        UIElementAutomationPeer.CreatePeerForElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnStop(object sender, RoutedEventArgs e) => Stop();
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        Stop();
        base.OnClosed(e);
    }
}
