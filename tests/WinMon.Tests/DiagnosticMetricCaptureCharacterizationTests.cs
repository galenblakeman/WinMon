using System.Reflection;
using System.Windows;
using System.Windows.Automation;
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
    [Test]
    [Category("Integration")]
    public void MetricCaptureDiagnosticWorkflowCapturesBothModesAndRestoresFullView()
    {
        using var fixture = new MetricCaptureDiagnostic(_directory, activate: true);
        TestDispatcher.Run(() => fixture.Workflow());
        foreach (var name in new[] { "cpu", "cpu-thermal", "memory", "disk", "gpu" })
        {
            fixture.AssertPng(name, false);
            fixture.AssertPng(name, true);
        }

        foreach (var name in new[] { "cpu", "memory", "disk", "gpu" })
            fixture.AssertClosed(fixture.Metric(name));
        Assert.That(Directory.GetFiles(_directory, "*.png"), Has.Length.EqualTo(10));
        Assert.That(fixture.Window.CompactMode, Is.False);
    }

    private sealed class MetricCaptureDiagnostic : IDisposable
    {
        private readonly UpdateUi _ui;
        private readonly string _output;
        internal MainWindow Window => _ui.Window;
        internal List<ToolTip> Opened { get; } = [];

        internal MetricCaptureDiagnostic(string directory, string? output = null, bool activate = false,
            bool showWindow = true)
        {
            _ui = new UpdateUi(directory, true);
            try
            {
                Directory.CreateDirectory(directory);
                _output = output ?? directory;
                Window.ApplyTheme(false, false);
                var style = new Style(typeof(ToolTip));
                style.Setters.Add(new EventSetter(ToolTip.OpenedEvent,
                    new RoutedEventHandler((sender, _) => Opened.Add((ToolTip)sender))));
                Application.Current.Resources[typeof(ToolTip)] = style;
                Window.Session.Record(new MonitorSample(DateTimeOffset.UnixEpoch, 7, [], 0)
                {
                    Resources = new ResourceSample
                        { TotalMemoryBytes = 32UL * 1_073_741_824, UsedMemoryBytes = 16UL * 1_073_741_824 }
                });
                Window.ShowActivated = activate;
                Window.ShowInTaskbar = false;
                Window.Title = "Owned metric capture diagnostic fixture";
                Window.Width = 1000;
                Window.Height = 840;
                if (!showWindow) return;
                Window.Show();
                if (activate) Window.Activate();
                TestDispatcher.Run(() => Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task);
            }
            catch
            {
                _ui.Dispose();
                throw;
            }
        }

        internal MetricReadout Metric(string name)
        {
            return name switch
            {
                "cpu" => Window.CpuMetric, "memory" => Window.MemoryMetric,
                "gpu" => Window.GpuMetric, _ => Window.DiskMetric
            };
        }

        internal Task Workflow()
        {
            return typeof(WindowDiagnostics)
                .GetMethod("CaptureMetricDetailsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Func<string, string, CancellationToken, Task>>(new WindowDiagnostics(Window))(_output,
                    "owned", default);
        }

        internal void AssertPng(string name, bool compact)
        {
            using var stream = File.Open(
                Path.Combine(_output, $"tooltip-{name}-owned-{(compact ? "compact" : "full")}.png"),
                FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                .Frames.Single();
            Assert.That(frame.PixelWidth, Is.GreaterThan(0));
            Assert.That(frame.PixelHeight, Is.GreaterThan(0));
            Assert.That(frame.DpiX, Is.EqualTo(96).Within(.1));
        }

        internal void AssertClosed(MetricReadout metric)
        {
            Assert.That(Opened.All(tooltip => !tooltip.IsOpen), Is.True);
            var details = (MetricDetails)metric.ToolTip;
            details.Rows[0].Value = "owned closed-details marker";
            Window.RefreshVisiblePresentation();
            Assert.That(details.Rows[0].Value, Is.EqualTo("owned closed-details marker"));
            Assert.That(Window.Session.HasLiveSample, Is.False);
        }

        public void Dispose()
        {
            foreach (var tooltip in Opened) tooltip.IsOpen = false;
            _ui.Dispose();
        }
    }
}