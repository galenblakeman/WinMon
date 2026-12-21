using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Shell;
using Microsoft.Win32;
using WinMon.Controls;
using WinMon.DiskSpeed;
using WinMon.MemorySpeedTest;
using WinMon.Preferences;
using WinMon.SpeedTest;
using WinMon.Stress;

namespace WinMon.PerformanceTests;

internal enum PerformanceTestKind
{
    Stress,
    Memory,
    Disk,
    Network
}

// Stored in a navigation item's Tag; the window's item style turns it into the visible and accessible status.
internal enum PerformanceTestState
{
    Running,
    Finished
}

internal partial class PerformanceTestsWindow
{
    internal const string Argument = "--performance-tests";
    internal const string InstanceMutex = @"Local\WinMon.PerformanceTests";

    private readonly MonitorPreferences _preferences;
    private readonly Dictionary<PerformanceTestKind, PerformanceTestPage> _pages = [];
    private PerformanceTestKind? _active;
    private bool _confirmingClose;
    private bool _closeAfterRun;
    private bool _closed;

    // ES_CONTINUOUS | ES_SYSTEM_REQUIRED: keep the PC awake while a test runs, without forcing the display on.
    private const uint KeepAwake = 0x80000001;
    private const uint ReleaseAwake = 0x80000000;

    internal PerformanceTestsWindow(MonitorPreferences preferences,
        PerformanceTestKind initial = PerformanceTestKind.Stress,
        PerformanceTestPage? initialPage = null)
    {
        _preferences = preferences;
        InitializeComponent();
        WindowTheme.Attach(this);
        SystemEvents.UserPreferenceChanged += OnThemeChanged;
        if (initialPage is not null) AttachPage(initial, initialPage);
        Navigation.SelectedIndex = (int)initial;
    }

    internal static string ActivationEvent(PerformanceTestKind? kind)
    {
        return kind is null ? @"Local\WinMon.PerformanceTests.Show" : $@"Local\WinMon.PerformanceTests.Show.{kind}";
    }

    internal void Restore(PerformanceTestKind? kind)
    {
        if (_closed) return;
        if (kind is { } page) Navigation.SelectedIndex = (int)page;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void OnTestSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, Navigation)) return;
        if (Navigation.SelectedIndex < 0)
        {
            if (e.RemovedItems.Count > 0) Navigation.SelectedItem = e.RemovedItems[0];
            return;
        }

        var kind = (PerformanceTestKind)Navigation.SelectedIndex;
        var selected = (ListBoxItem)Navigation.SelectedItem;
        if (selected.Tag is PerformanceTestState.Finished) selected.Tag = null;
        if (!_pages.TryGetValue(kind, out var page))
        {
            page = kind switch
            {
                PerformanceTestKind.Stress => new StressTestView(_preferences),
                PerformanceTestKind.Memory => new MemorySpeedTestView(),
                PerformanceTestKind.Disk => new DiskSpeedTestView(),
                PerformanceTestKind.Network => new SpeedTestView(),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            AttachPage(kind, page);
        }

        PageContent.Content = page;
        PageScroll.ScrollToTop();
        UpdateFooter();
    }

    private void AttachPage(PerformanceTestKind kind, PerformanceTestPage page)
    {
        _pages.Add(kind, page);
        // Keep the chart's flexible height while allowing long translations and large text to scroll.
        page.MinHeight = 420;
        page.Footer.RunButton.Click += async (_, _) => await RunOrStopAsync(kind);
    }

    private void UpdateFooter()
    {
        var kind = _active ?? (PerformanceTestKind)Navigation.SelectedIndex;
        FooterContent.Content = _pages[kind].Footer;
    }

    internal async Task RunOrStopAsync(PerformanceTestKind kind)
    {
        if (_closed || _confirmingClose || _closeAfterRun) return;
        if (_active is { } active)
        {
            if (active == kind && _pages[active].Footer.RunButton.IsEnabled)
                await _pages[active].RunOrStopAsync();
            return;
        }

        if ((int)kind != Navigation.SelectedIndex || !_pages[kind].Footer.RunButton.IsEnabled) return;

        var page = _pages[kind];
        var navigationItem = (ListBoxItem)Navigation.Items[(int)kind];
        _active = kind;
        navigationItem.Tag = PerformanceTestState.Running;
        page.Footer.RunHeading.Text = Strings.Format(Strings.PerformanceTestsActive, AutomationProperties.GetName(navigationItem));
        page.Footer.RunHeading.Visibility = Visibility.Visible;
        ButtonIcon.SetData(page.Footer.RunButton, ButtonIcon.Stop);
        UpdateFooter();
        TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Indeterminate;
        SetThreadExecutionState(KeepAwake);
        try
        {
            await page.RunOrStopAsync();
        }
        finally
        {
            SetThreadExecutionState(ReleaseAwake);
            TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
            _active = null;
            // Mark a run that ended out of sight until its page is opened again.
            navigationItem.Tag = Navigation.SelectedItem == navigationItem ? null : PerformanceTestState.Finished;
            page.Footer.RunHeading.Visibility = Visibility.Collapsed;
            ButtonIcon.SetData(page.Footer.RunButton, ButtonIcon.Start);
            UpdateFooter();
            if (_closeAfterRun && !_closed) Close();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_active is null && !_confirmingClose) return;
        // Closing again after Stop and close stops waiting. Process exit ends the stress worker's job and
        // deletes the disk test file; the next disk test removes its empty folder.
        if (_closeAfterRun) return;
        e.Cancel = true;
        if (!_confirmingClose)
        {
            _confirmingClose = true;
            Dispatcher.BeginInvoke(ConfirmClose);
        }
    }

    private async void ConfirmClose()
    {
        try
        {
            if (_active is not null && !MessageDialog.Confirm(this, Strings.PerformanceTestsCloseRunning,
                    Strings.PerformanceTestsTitle, Strings.PerformanceTestsStopAndClose)) return;
            _closeAfterRun = true;
        }
        finally
        {
            _confirmingClose = false;
        }

        if (_active is not { } active)
        {
            Close();
            return;
        }

        var page = _pages[active];
        if (page.Footer.RunButton.IsEnabled) await page.RunOrStopAsync();
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.F5 || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        await RunOrStopAsync(_active ?? (PerformanceTestKind)Navigation.SelectedIndex);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        SystemEvents.UserPreferenceChanged -= OnThemeChanged;
        foreach (var page in _pages.Values) page.ClosePage();
        base.OnClosed(e);
    }

    private void OnThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            ApplicationTheme.Apply(_preferences);
            foreach (var page in _pages.Values) page.RefreshChart();
        });
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint SetThreadExecutionState(uint flags);
}