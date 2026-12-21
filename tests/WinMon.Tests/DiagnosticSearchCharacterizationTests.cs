using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Diagnostics;
using DependencyPropertyDescriptor = System.ComponentModel.DependencyPropertyDescriptor;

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
            "process-sort-Handles-live.png", "process-sort-Handles-grouped.png", "process-sort-Handles-history.png"
        };
        Assert.That(Directory.GetFiles(_directory, "*.png").Select(Path.GetFileName), Is.EquivalentTo(expected));
        foreach (var file in expected)
            fixture.AssertPng(file, file == "process-search-wide.png" ? visualWidth + 886 - width : visualWidth, width);
        Assert.That(File.ReadAllText(Path.Combine(_directory, "search-passed.txt")),
            Is.EqualTo("Native search filtering, clear, count sorting and header checks passed."));
        fixture.AssertFinalState(width);
    }

    private sealed class SearchDiagnostic : IDisposable
    {
        private readonly UpdateUi _ui;
        private readonly string _directory;
        private readonly List<Action> _cleanup = [];
        internal MainWindow Window => _ui.Window;

        internal SearchDiagnostic(string directory, double width = 1000, bool seed = true)
        {
            _ui = new UpdateUi(directory, true);
            try
            {
                _directory = directory;
                Directory.CreateDirectory(directory);
                Window.ApplyTheme(false, false);
                if (seed)
                {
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
                }

                Window.ShowActivated = false;
                Window.ShowInTaskbar = false;
                Window.Title = "Owned search diagnostic fixture";
                Window.Width = width;
                Window.Height = 840;
                Window.Show();
                TestDispatcher.Run(() => Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task);
                Window.RefreshVisiblePresentation();
                if (seed) Assert.That(Window.Processes.Rows.Any(row => row.Visibility == Visibility.Visible), Is.True);
            }
            catch
            {
                _ui.Dispose();
                throw;
            }
        }

        internal Task Start(string? output = null, CancellationToken token = default)
        {
            return new WindowDiagnostics(Window).CaptureSearchDiagnosticsAsync(output ?? _directory, token);
        }

        internal void Reject(string message)
        {
            var error = Assert.Throws<InvalidOperationException>(() => TestDispatcher.Run(() => Start()));
            Assert.That(error!.Message, Is.EqualTo(message));
            Assert.That(Window.Session.HasLiveSample, Is.False);
        }

        internal void Cleanup(Action action)
        {
            _cleanup.Add(action);
        }

        internal void ForceProperty(DependencyObject element, DependencyProperty property, object badValue,
            Func<bool>? when = null)
        {
            var descriptor = DependencyPropertyDescriptor.FromProperty(property, element.GetType());
            Assert.That(descriptor, Is.Not.Null);
            EventHandler apply = (_, _) =>
            {
                if ((when?.Invoke() ?? true) && !Equals(element.GetValue(property), badValue))
                    element.SetValue(property, badValue);
            };
            descriptor.AddValueChanged(element, apply);
            Cleanup(() => descriptor.RemoveValueChanged(element, apply));
        }

        internal void AssertPng(string file, double expectedWidth, double artifactWidth)
        {
            using var stream = File.Open(Path.Combine(_directory, file), FileMode.Open, FileAccess.ReadWrite,
                FileShare.None);
            var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                .Frames.Single();
            Assert.That(frame.PixelWidth, Is.EqualTo((int)Math.Ceiling(expectedWidth)));
            Assert.That(frame.PixelHeight, Is.GreaterThan(0));
            Assert.That(frame.DpiX, Is.EqualTo(96).Within(.1));
            var directory = TestContext.Parameters.Get("SearchDiagnosticArtifactDirectory", "");
            if (directory.Length == 0) return;
            Directory.CreateDirectory(directory);
            using var copy = File.Create(Path.Combine(directory, $"{artifactWidth:0}-{file}"));
            stream.Position = 0;
            stream.CopyTo(copy);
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
            foreach (var cleanup in _cleanup.AsEnumerable().Reverse()) cleanup();
            _ui.Dispose();
        }
    }
}