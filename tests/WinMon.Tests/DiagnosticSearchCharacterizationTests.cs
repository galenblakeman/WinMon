using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Diagnostics;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase(1000)]
    [TestCase(1400)]
    [Category("Integration")]
    public void SearchDiagnosticPreservesAllCapturesSortingAndFinalLiveState(double width)
    {
        using var fixture = new SearchDiagnostic(_directory, width);
        var visualWidth = ((FrameworkElement)fixture.Window.Content).ActualWidth;
        TestDispatcher.Run(() => fixture.Start());
        var expected = new[]
        {
            "process-search-empty.png", "process-search-idle.png", "process-search-wide.png",
            "process-sort-Threads-live.png", "process-sort-Threads-grouped.png", "process-sort-Threads-history.png",
            "process-sort-Handles-live.png", "process-sort-Handles-grouped.png", "process-sort-Handles-history.png",
            "process-sort-GpuMemory-live.png", "process-sort-GpuMemory-grouped.png",
            "process-sort-GpuMemory-history.png"
        };
        Assert.That(Directory.GetFiles(_directory, "*.png").Select(Path.GetFileName), Is.EquivalentTo(expected));
        foreach (var file in expected)
            fixture.AssertPng(file, file == "process-search-wide.png" ? visualWidth + 886 - width : visualWidth);
        Assert.That(File.ReadAllText(Path.Combine(_directory, "search-passed.txt")),
            Is.EqualTo("Native search filtering, clear, count sorting and header checks passed."));
        fixture.AssertFinalState(width);
    }

    private sealed class SearchDiagnostic : IDisposable
    {
        private readonly UpdateUi _ui;
        private readonly string _directory;
        internal MainWindow Window => _ui.Window;

        internal SearchDiagnostic(string directory, double width)
        {
            _ui = new UpdateUi(directory, true);
            try
            {
                _directory = directory;
                Directory.CreateDirectory(directory);
                Window.ApplyTheme(false, false);
                var process = new ProcessUsage(int.MaxValue - 400, 100, "owned search process", 3, 1_048_576)
                    { HasAppWindow = true, ThreadCount = 7, HandleCount = 11 };
                TestDispatcher.Run(() => ProcessIconProvider.GetAsync(process));
                var resources = new ResourceSample
                {
                    TotalMemoryBytes = 32UL * 1_073_741_824,
                    UsedMemoryBytes = 16UL * 1_073_741_824
                };
                Window.Session.Record(new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(1), 7, [process], 0)
                    { Resources = resources });
                Window.Session.Record(new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(2), 9,
                        [process with { CpuPercent = 4, ThreadCount = 9, HandleCount = 15 }], 0)
                    { Resources = resources });

                Window.ShowActivated = false;
                Window.ShowInTaskbar = false;
                Window.Title = "Owned search diagnostic fixture";
                Window.Width = width;
                Window.Height = 840;
                Window.Show();
                TestDispatcher.Run(() => Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task);
                Window.RefreshVisiblePresentation();
                Assert.That(Window.Processes.Rows.Any(row => row.Visibility == Visibility.Visible), Is.True);
            }
            catch
            {
                _ui.Dispose();
                throw;
            }
        }

        internal Task Start()
        {
            return new WindowDiagnostics(Window).CaptureSearchDiagnosticsAsync(_directory, CancellationToken.None);
        }

        internal void AssertPng(string file, double expectedWidth)
        {
            using var stream = File.Open(Path.Combine(_directory, file), FileMode.Open, FileAccess.ReadWrite,
                FileShare.None);
            var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                .Frames.Single();
            Assert.That(frame.PixelWidth, Is.EqualTo((int)Math.Ceiling(expectedWidth)));
            Assert.That(frame.PixelHeight, Is.GreaterThan(0));
            Assert.That(frame.DpiX, Is.EqualTo(96).Within(.1));
        }

        internal void AssertFinalState(double width)
        {
            Assert.That(Window.Width, Is.EqualTo(width));
            Assert.That(Window.ActivitySearchBox.Text, Is.Empty);
            Assert.That(Window.ClearSearchButton.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(Window.ActivitySearchPlaceholder.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(Window.Preferences.ProcessSort, Is.EqualTo(ProcessSort.Cpu));
            Assert.That(Window.Processes.ProcessSortSelector.SelectedIndex, Is.EqualTo((int)ProcessSort.Cpu));
            // The diagnostic clears SelectedSample before its individual-chip assignment, but
            // Processes.IsHistorical still preserves the live grouped preference for that change.
            Assert.That(Window.Preferences.GroupProcesses, Is.True);
            Assert.That(Window.Processes.GroupedChip.IsChecked, Is.True);
            Assert.That(Window.Processes.IndividualChip.IsChecked, Is.False);
            Assert.That(Window.SelectedSample, Is.Null);
            Assert.That(Window.Session.HasLiveSample, Is.False);
        }

        public void Dispose()
        {
            _ui.Dispose();
        }
    }
}