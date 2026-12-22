using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using MonCore.Monitoring;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using MenuItem = System.Windows.Controls.MenuItem;
using Point = System.Windows.Point;
using ToolTip = System.Windows.Controls.ToolTip;

// ReSharper disable StringLiteralTypo

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    private async Task CaptureTitleMenuAsync(string output, CancellationToken cancellationToken)
    {
        if (!window.FileMenu.Items.Contains(window.SettingsMenuItem) ||
            !window.ToolsMenu.Items.Contains(window.HardwareInfoMenuItem) ||
            !window.ToolsMenu.Items.Contains(window.PerformanceTestsMenuItem))
            throw new InvalidOperationException("The File and Tools menus do not expose their expected commands.");

        var tools = window.ToolsMenu;
        var expand =
            (IExpandCollapseProvider)new MenuItemAutomationPeer(tools).GetPattern(PatternInterface.ExpandCollapse);
        expand.Expand();
        try
        {
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken);
            if (tools.Template.FindName("PART_Popup", tools) is not Popup
                {
                    IsOpen: true, Child: FrameworkElement popup
                } ||
                !window.PerformanceTestsMenuItem.IsVisible)
                throw new InvalidOperationException("The Tools submenu did not become visible.");
            await CaptureGalleryVisualAsync(popup, Path.Combine(output, "tools-menu.png"), 1, cancellationToken);
        }
        finally
        {
            expand.Collapse();
        }
    }

    private async Task CaptureFeatureTabHelpAsync(string output, CancellationToken cancellationToken)
    {
        foreach (var (tab, help, name) in new[]
                 {
                     (window.ProcessesTab, Strings.ProcessesTabHelp, "processes"),
                     (window.ServicesTab, Strings.ServicesTabHelp, "services"),
                     (window.UsageTab, Strings.UsageTabHelp, "usage"),
                     (window.ConnectionsTab, Strings.ConnectionsTabHelp, "connections")
                 })
        {
            if (tab.ToolTip is not string text || text != help)
                throw new InvalidOperationException($"The {name} tab did not explain its view.");
            var tooltip = new ToolTip { Content = text, PlacementTarget = tab, Placement = PlacementMode.Bottom };
            try
            {
                tooltip.IsOpen = true;
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken);
                tooltip.UpdateLayout();
                await CaptureGalleryVisualAsync(tooltip, Path.Combine(output, $"tab-help-{name}.png"), 1,
                    cancellationToken);
            }
            finally
            {
                tooltip.IsOpen = false;
            }
        }
    }

    private void VerifyFeatureHeaderWidths()
    {
        // Check the compact process toolbar at the minimum and wider supported window sizes.
        var headerWidth = window.Width;
        var originalCulture = Strings.Culture;
        try
        {
            foreach (var width in new[] { window.MinWidth, 886, 1000 })
            {
                window.Width = width;
                window.UpdateLayout();
                ValidateTitleBar();
            }

            window.Width = window.MinWidth;
            foreach (var language in AppLanguages.Choices.Where(choice => choice.Name != AppLanguages.SystemDefault))
            {
                Strings.SetCulture(CultureInfo.GetCultureInfo(language.Name));
                window.UpdateCompactButton();
                window.UpdateLayout();
                ValidateTitleBarChrome();
            }
        }
        finally
        {
            Strings.SetCulture(originalCulture);
            window.UpdateCompactButton();
            window.Width = headerWidth;
            window.UpdateLayout();
        }
    }

    private void ValidateLocalizedTitleBarActions(string language)
    {
        var right = 0.0;
        foreach (var action in new Control[]
                 {
                     window.FileMenu, window.ViewMenu, window.ToolsMenu, window.HelpMenu
                 })
        {
            var bounds = action.TransformToAncestor(window.TitleBarArea).TransformBounds(new Rect(action.RenderSize));
            if (bounds.Left < right - 0.5 || bounds.Right > window.TitleBarArea.ActualWidth + 0.5)
                throw new InvalidOperationException($"{action.Name} overlaps another title-bar action in {language}.");
            right = bounds.Right;
        }
    }

    private async Task CaptureFeatureExportsAsync(string output, CancellationToken cancellationToken)
    {
        var exportTheme = window.Preferences;
        try
        {
            foreach (var (theme, kind) in new[]
                     {
                         ("Dark", CsvExportKind.UsageTotals), ("Light", CsvExportKind.ResourceHistory),
                         ("Slate", CsvExportKind.ProcessSamples), ("Dark", CsvExportKind.Services),
                         ("Light", CsvExportKind.Connections), ("Dark", CsvExportKind.NetworkTraffic)
                     })
            {
                window.Preferences = exportTheme with { Theme = theme };
                window.ApplyTheme();
                var export = new CsvExportDialog(kind) { Owner = window };
                try
                {
                    export.Show();
                    export.UpdateLayout();
                    if (export.TimeChoices.Visibility != (kind == CsvExportKind.UsageTotals
                            ? Visibility.Collapsed
                            : Visibility.Visible) ||
                        export.FileNameBox.Text.Length == 0)
                        throw new InvalidOperationException(
                            "Export dialog showed the wrong time choices or file name.");
                    if (ButtonIcon.GetData(export.SaveButton) is null ||
                        ButtonIcon.GetData(export.CancelButton) is null ||
                        !export.SaveButton.IsEnabled ||
                        export.SaveButton.Background is not SolidColorBrush saveBackground ||
                        export.SaveButton.Foreground is not SolidColorBrush saveText ||
                        ChartPalettes.ContrastRatio(saveBackground.Color, saveText.Color) < 4.5)
                        throw new InvalidOperationException("Export Save button lacks readable text contrast.");
                    await CaptureGalleryVisualAsync((FrameworkElement)export.Content,
                        Path.Combine(output, $"export-{theme.ToLowerInvariant()}-{kind}.png"),
                        1, cancellationToken);
                }
                finally
                {
                    export.Close();
                }
            }
        }
        finally
        {
            window.Preferences = exportTheme;
            window.ApplyTheme();
        }
    }

    private async Task CaptureFeatureHardwareAsync(string output, CancellationToken cancellationToken)
    {
        var hardware = await Task.Run(WindowsHardwareInfo.Read, cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(output, "hardware.json"),
            JsonSerializer.Serialize(hardware, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
        string? copiedInfo = null;
        // The window shows the inventory already read above instead of querying WMI a second time.
        var info = new HardwareInfoWindow(text => copiedInfo = text, () => hardware) { Owner = window };
        try
        {
            info.Show();
            await info.Ready.WaitAsync(cancellationToken);
            info.UpdateLayout();
            var copyButton = info.CopyButton;
            if (!copyButton.IsEnabled)
                throw new InvalidOperationException("Copy did not become available after loading information.");
            copyButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            if (copiedInfo is null || !copiedInfo.StartsWith(Strings.Format(Strings.ProductVersion, AppInfo.Version),
                    StringComparison.Ordinal) ||
                !copiedInfo.Contains(Strings.InstalledMemory, StringComparison.Ordinal) ||
                !copiedInfo.Contains(Strings.PhysicalDrives, StringComparison.Ordinal))
                throw new InvalidOperationException("Copy did not export the loaded information.");
            await File.WriteAllTextAsync(Path.Combine(output, "copied-info.txt"), copiedInfo, cancellationToken);
            await CaptureGalleryVisualAsync((FrameworkElement)info.Content, Path.Combine(output, "hardware-info.png"),
                1,
                cancellationToken);
            await CaptureFeatureHardwareSectionsAsync(info, output, cancellationToken);
            await CaptureFeatureInfoThemesAsync(info, output, cancellationToken);
        }
        finally
        {
            info.Close();
        }
    }

    private async Task CaptureFeatureHardwareSectionsAsync(HardwareInfoWindow info, string output,
        CancellationToken cancellationToken)
    {
        var hardwareScroll = info.HardwareScroll;
        var sections = info.Sections;
        var sectionIndex = 0;
        foreach (var expander in sections.Children.OfType<Expander>())
        {
            expander.IsExpanded = true;
            info.UpdateLayout();
            hardwareScroll.ScrollToVerticalOffset(expander.TransformToAncestor(sections).Transform(new Point()).Y -
                                                  24);
            await CaptureGalleryVisualAsync((FrameworkElement)info.Content, Path.Combine(output,
                $"hardware-section-{sectionIndex++}.png"), 1, cancellationToken);
            expander.IsExpanded = false;
        }
    }

    private async Task CaptureFeatureInfoThemesAsync(HardwareInfoWindow info, string output,
        CancellationToken cancellationToken)
    {
        var infoPreferences = window.Preferences;
        var about = new AboutWindow { Owner = window };
        var licenses = new ThirdPartyLicensesWindow { Owner = window };
        try
        {
            about.Show();
            licenses.Show();
            about.SetUpdateState(Strings.Format(Strings.UpdateAvailable, "99.0.0"), true);
            foreach (var theme in new[] { "Dark", "Light" })
            {
                window.Preferences = infoPreferences with { Theme = theme };
                window.ApplyTheme();
                var suffix = theme.ToLowerInvariant();
                await CaptureGalleryWindowAsync(info, Path.Combine(output, $"hardware-{suffix}.png"),
                    cancellationToken);
                await CaptureGalleryWindowAsync(about, Path.Combine(output, $"about-{suffix}.png"), cancellationToken);
                await CaptureGalleryWindowAsync(licenses, Path.Combine(output, $"licenses-{suffix}.png"),
                    cancellationToken);
            }

            info.Width = info.MinWidth;
            info.Height = info.MinHeight;
            about.Width = about.MinWidth;
            about.Height = about.MinHeight;
            licenses.Width = licenses.MinWidth;
            licenses.Height = licenses.MinHeight;
            await CaptureGalleryWindowAsync(info, Path.Combine(output, "hardware-minimum.png"), cancellationToken);
            await CaptureGalleryWindowAsync(about, Path.Combine(output, "about-minimum.png"), cancellationToken);
            await CaptureGalleryWindowAsync(licenses, Path.Combine(output, "licenses-minimum.png"),
                cancellationToken);
        }
        finally
        {
            licenses.Close();
            about.Close();
            window.Preferences = infoPreferences;
            window.ApplyTheme();
        }
    }

    private async Task CaptureFeatureGuideAsync(string output, CancellationToken cancellationToken)
    {
        var original = window.Preferences;
        var guide = new GuideWindow { Owner = window };
        try
        {
            guide.Show();
            var topics = guide.GuideTopics.Items.OfType<ListBoxItem>()
                .Where(item => item.Tag is StackPanel).ToArray();
            foreach (var topic in topics)
            {
                var panel = (StackPanel)topic.Tag;
                var buttons = panel.Children.OfType<Button>().Concat(
                    panel.Children.OfType<WrapPanel>().SelectMany(actions => actions.Children.OfType<Button>()));
                if (!buttons.Any() || buttons.Any(button =>
                        button.Tag is not string action || window.GuideTarget(action) is null))
                    throw new InvalidOperationException(
                        $"Guide topic {((TextBlock)topic.Content).Text} has an invalid action.");
            }

            foreach (var theme in new[] { "Dark", "Light" })
            {
                window.Preferences = original with { Theme = theme };
                window.ApplyTheme();
                WindowTheme.Apply(guide);
                for (var index = 0; index < topics.Length; index++)
                {
                    guide.GuideTopics.SelectedItem = topics[index];
                    guide.GuideTopics.ScrollIntoView(topics[index]);
                    guide.UpdateLayout();
                    await CaptureGalleryVisualAsync((FrameworkElement)guide.Content,
                        Path.Combine(output, $"guide-{theme.ToLowerInvariant()}-{index}.png"), 1, cancellationToken);
                }
            }

            guide.Width = guide.MinWidth;
            guide.Height = guide.MinHeight;
            guide.GuideTopics.SelectedItem = topics[0];
            guide.GuideTopics.ScrollIntoView(topics[0]);
            guide.UpdateLayout();
            if (!guide.CloseButton.IsVisible || Grid.GetRow(guide.GuideScroll) != 1 ||
                guide.GuideScroll.ScrollableHeight <= 0 || guide.GuideTopics.ActualHeight <= 0)
                throw new InvalidOperationException(
                    "Guide navigation and scrolling content must stack above Close at minimum size.");
            await CaptureGalleryVisualAsync((FrameworkElement)guide.Content,
                Path.Combine(output, "guide-minimum.png"), 1, cancellationToken);
        }
        finally
        {
            guide.Close();
            window.Preferences = original;
            window.ApplyTheme();
        }
    }

    private async Task CaptureFeatureKeyboardShortcutsAsync(string output, CancellationToken cancellationToken)
    {
        var original = window.Preferences;
        try
        {
            foreach (var theme in new[] { "Dark", "Light" })
            {
                window.Preferences = original with { Theme = theme };
                window.ApplyTheme();
                var capture = window.Dispatcher.InvokeAsync(async () =>
                {
                    var dialog = window.OwnedWindows.OfType<KeyboardShortcutsWindow>().Single();
                    try
                    {
                        await CaptureGalleryVisualAsync((FrameworkElement)dialog.Content,
                            Path.Combine(output, $"keyboard-shortcuts-{theme.ToLowerInvariant()}.png"), 1,
                            cancellationToken);
                        if (theme != "Light") return;

                        dialog.Width = dialog.MinWidth;
                        dialog.Height = dialog.MinHeight;
                        dialog.UpdateLayout();
                        if (!dialog.CloseButton.IsVisible || dialog.ShortcutScroll.ScrollableHeight <= 0)
                            throw new InvalidOperationException(
                                "Keyboard shortcuts must scroll above Close at minimum size.");
                        dialog.ShortcutScroll.ScrollToEnd();
                        await CaptureGalleryVisualAsync((FrameworkElement)dialog.Content,
                            Path.Combine(output, "keyboard-shortcuts-minimum.png"), 1, cancellationToken);
                    }
                    finally
                    {
                        dialog.Close();
                    }
                }, DispatcherPriority.ApplicationIdle);
                window.KeyboardShortcutsMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await capture.Task.Unwrap();
            }
        }
        finally
        {
            window.Preferences = original;
            window.ApplyTheme();
        }
    }

    private async Task CaptureFeaturePalettesAsync(MonitorPreferences original, string output,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var theme in new[] { "Dark", "Light" })
            foreach (var palette in ChartPalettes.Names)
            {
                window.Preferences = original with { Theme = theme, ChartPalette = palette };
                window.ApplyTheme();
                window.RefreshPresentation();
                var fileName = string.Concat(palette.ToLowerInvariant()
                    .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c));
                await CaptureAsync(Path.Combine(output, $"palette-{fileName}-{theme.ToLowerInvariant()}.png"), 1,
                    cancellationToken);
            }
        }
        finally
        {
            window.Preferences = original;
            window.ApplyTheme();
            window.RefreshPresentation();
        }
    }

    private async Task CaptureFeatureProcessMenuAsync(MonitorPreferences original, string output,
        CancellationToken cancellationToken)
    {
        var row = window.Processes.Rows.First(r => r.Visibility == Visibility.Visible);
        // Exercise menu creation without invoking the destructive command.
        row.PrepareProcessMenu();
        var menu = row.ContextMenu ?? throw new InvalidOperationException("Process context menu was not created.");
        var items = menu.Items.OfType<MenuItem>().ToArray();
        var item = items.Last();
        VerifyLiveProcessMenu(items, item);
        try
        {
            menu.PlacementTarget = row;
            menu.IsOpen = true;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken);
            menu.UpdateLayout();
            await CaptureGalleryVisualAsync(menu, Path.Combine(output, "process-context-menu.png"), 1,
                cancellationToken);
            var enabled = item.IsEnabled;
            try
            {
                foreach (var theme in new[] { "Dark", "Light" })
                {
                    window.Preferences = original with { Theme = theme };
                    window.ApplyTheme();
                    foreach (var isEnabled in new[] { true, false })
                    {
                        item.IsEnabled = isEnabled;
                        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken);
                        menu.UpdateLayout();
                        await CaptureGalleryVisualAsync(menu, Path.Combine(output,
                                $"process-context-menu-{theme.ToLowerInvariant()}-{(isEnabled ? "enabled" : "disabled")}.png"),
                            1, cancellationToken);
                    }
                }
            }
            finally
            {
                item.IsEnabled = enabled;
                window.Preferences = original;
                window.ApplyTheme();
            }
        }
        finally
        {
            menu.IsOpen = false;
        }

        VerifyHistoricalAndGroupedProcessMenu(row, menu);
    }

    private static void VerifyLiveProcessMenu(MenuItem[] items, MenuItem endProcess)
    {
        var priority = items.SingleOrDefault(i => Equals(i.Header, Strings.SetPriority));
        var requiredActions = new[]
        {
            Strings.ProcessProperties + "…", Strings.CopyDetails,
            Strings.ShowInConnections, Strings.ShowInUsage
        };
        if (requiredActions.Any(label => items.Count(i => Equals(i.Header, label)) != 1) ||
            priority?.Items.Count != ProcessPriorityChanger.Choices.Length ||
            items.Where(i => i != priority).Any(i => i.Icon is null) ||
            endProcess.ToolTip as string != Strings.AvailableForLiveProcesses)
            throw new InvalidOperationException("Process context menu did not capture its target.");
    }

    private void VerifyHistoricalAndGroupedProcessMenu(ProcessRow row, ContextMenu menu)
    {
        var selection = window.SelectedSample;
        try
        {
            window.SelectedSample = window.Session.History.Latest;
            window.RefreshPresentation();
            row.PrepareProcessMenu();
            if (menu.Items.OfType<MenuItem>().Last().IsEnabled ||
                menu.Items.OfType<MenuItem>().Single(i => (string)i.Header == Strings.CreateDumpFile + "…").IsEnabled)
                throw new InvalidOperationException("Historical rows allowed process termination.");
            window.SelectedSample = null;
            window.RefreshPresentation();
            window.Processes.GroupedChip.IsChecked = true;
            window.RefreshPresentation();
            row.PrepareProcessMenu();
            if (menu.Items.OfType<MenuItem>().Last().Header is not string groupHeader ||
                !groupHeader.Contains(Strings.Format(Strings.EndGroupMenu, "").Trim(), StringComparison.Ordinal))
                throw new InvalidOperationException("Grouped rows did not offer group termination.");
        }
        finally
        {
            window.Processes.IndividualChip.IsChecked = true;
            window.SelectedSample = selection;
            window.RefreshPresentation();
        }
    }

    private async Task CaptureFeatureProcessDialogsAsync(MonitorPreferences original, string output,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var theme in new[] { "Dark", "Light" })
            {
                window.Preferences = original with { Theme = theme };
                window.ApplyTheme();
                var example = new ProcessUsage(12345, DateTime.UtcNow.AddHours(-2).ToFileTimeUtc(), "example.exe", 4.2,
                    100 * 1_048_576, 230_000)
                {
                    ImagePath = @"C:\Program Files\Example\example.exe", AppName = "Example application",
                    FileVersion = "1.2.3.4", ProductVersion = "1.2 release",
                    Publisher = "Example publisher", ThreadCount = 12, HandleCount = 240, PrivateBytes = 80 * 1_048_576
                };
                var snapshot = new ProcessDetailsSnapshot(example, false, DateTimeOffset.Now, false, true, "")
                {
                    Inspection = new ProcessInspection(false, "example.exe --mode smoke",
                        new ProcessOwner("EXAMPLE\\user", 1, true),
                        new ProcessSignature(ProcessSignatureStatus.Verified, "Example publisher")),
                    Parent = new ProcessParent(new ProcessUsage(4321, 1, "launcher.exe", 0), false)
                };
                var culture = Strings.Culture;
                Strings.SetCulture(CultureInfo.GetCultureInfo("de"));
                var german = new ProcessPropertiesWindow(
                        snapshot with { Parent = new ProcessParent(null, true), Process = example with { ParentProcessId = 4321 } },
                        _ => { }) { Width = 380 };
                Strings.SetCulture(culture);
                foreach (var dialog in new Window[]
                         {
                             new ProcessPropertiesWindow(snapshot, _ => { }),
                             german,
                             new ProcessAffinityDialog(0b0011, 0b1111, false),
                             new SuspendedProcessCloseDialog(),
                             new ProcessDumpDialog(example, () => false)
                         })
                {
                    dialog.Owner = window;
                    try
                    {
                        dialog.Show();
                        dialog.UpdateLayout();
                        var dialogName = dialog switch
                        {
                            ProcessPropertiesWindow => dialog.Width < 500
                                ? "process-properties-narrow-de" : "process-properties",
                            ProcessAffinityDialog => "process-affinity",
                            SuspendedProcessCloseDialog => "process-suspension-close",
                            _ => "process-dump"
                        };
                        await CaptureGalleryVisualAsync(dialog, Path.Combine(output,
                                $"{dialogName}-{theme.ToLowerInvariant()}.png"),
                            1, cancellationToken);
                        if (dialog is ProcessAffinityDialog)
                        {
                            dialog.SizeToContent = SizeToContent.Manual;
                            dialog.Width = dialog.MinWidth;
                            dialog.Height = dialog.MinHeight;
                            dialog.UpdateLayout();
                            await CaptureGalleryVisualAsync(dialog, Path.Combine(output,
                                $"{dialogName}-{theme.ToLowerInvariant()}-minimum.png"), 1, cancellationToken);
                        }
                    }
                    finally
                    {
                        dialog.Close();
                    }
                }

                foreach (var confirmation in new[] { true, false })
                {
                    var text = confirmation
                        ? Strings.Format(Strings.EndGroupConfirmation, 2, "Example") +
                          "\n\nExample (PID 12345)\nExample (PID 12346)"
                        : Strings.AccessDeniedWindowsDidNotAllowWinMonToEndThis;
                    var dialog = new ProcessActionDialog(text, confirmation) { Owner = window };
                    try
                    {
                        // Show non-modally for a screenshot; never invoke termination in diagnostics.
                        dialog.Show();
                        dialog.UpdateLayout();
                        await CaptureGalleryVisualAsync((FrameworkElement)dialog.Content, Path.Combine(output,
                                $"process-dialog-{theme.ToLowerInvariant()}-{(confirmation ? "confirmation" : "result")}.png"),
                            1, cancellationToken);
                    }
                    finally
                    {
                        dialog.Close();
                    }
                }
            }
        }
        finally
        {
            window.Preferences = original;
            window.ApplyTheme();
        }
    }
}
