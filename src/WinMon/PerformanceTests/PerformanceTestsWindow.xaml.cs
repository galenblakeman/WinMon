using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.Win32;
using WinMon.Controls;
using WinMon.DiskSpeed;
using WinMon.MemorySpeedTest;
using WinMon.Preferences;
using WinMon.SpeedTest;
using WinMon.Stress;

namespace WinMon.PerformanceTests;

internal enum PerformanceTestKind { Stress, Memory, Disk, Network }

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

    internal PerformanceTestsWindow(MonitorPreferences preferences, PerformanceTestKind initial = PerformanceTestKind.Stress,
        PerformanceTestPage? initialPage = null)
    {
        _preferences = preferences;
        InitializeComponent();
        WindowTheme.Attach(this);
        SystemEvents.UserPreferenceChanged += OnThemeChanged;
        if (initialPage is not null) AttachPage(initial, initialPage);
        Navigation.SelectedIndex = (int)initial;
    }

    internal static string ActivationEvent(PerformanceTestKind? kind) =>
        kind is null ? @"Local\WinMon.PerformanceTests.Show" : $@"Local\WinMon.PerformanceTests.Show.{kind}";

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

        PageHeading.SetBinding(TextBlock.TextProperty,
            new Binding(nameof(ListBoxItem.Content)) { Source = Navigation.SelectedItem });
        PageContent.Content = page;
        // Keep the chart's flexible height while allowing long translations and large text to scroll.
        page.MinHeight = 420;
        PageScroll.ScrollToTop();
        UpdateFooter();
    }

    private void AttachPage(PerformanceTestKind kind, PerformanceTestPage page)
    {
        _pages.Add(kind, page);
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
        navigationItem.Tag = true;
        page.Footer.RunHeading.Text = Strings.Format(Strings.PerformanceTestsActive, (string)navigationItem.Content);
        page.Footer.RunHeading.Visibility = Visibility.Visible;
        ButtonIcon.SetData(page.Footer.RunButton, ButtonIcon.Stop);
        UpdateFooter();
        try
        {
            await page.RunOrStopAsync();
        }
        finally
        {
            _active = null;
            navigationItem.Tag = null;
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
        e.Cancel = true;
        if (!_confirmingClose && !_closeAfterRun)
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

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        SystemEvents.UserPreferenceChanged -= OnThemeChanged;
        foreach (var page in _pages.Values) page.ClosePage();
        base.OnClosed(e);
    }

    private void OnThemeChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            ApplicationTheme.Apply(_preferences);
            foreach (var page in _pages.Values) page.RefreshChart();
        });
}
