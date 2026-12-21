using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NUnit.Framework;
using WinMon.Diagnostics;
using DrawingPoint = System.Drawing.Point;
using DrawingRectangle = System.Drawing.Rectangle;
using Forms = System.Windows.Forms;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [Category("Integration")]
    public void PositionDiagnosticPreservesRealSettlingUserChoiceAndFinalCapture()
    {
        using var fixture = new PositionDiagnostic(_directory);
        var original = fixture.Bounds();
        TestDispatcher.Run(() => fixture.Start(useRealTime: true));
        var final = fixture.Bounds();
        Assert.That(Math.Abs(final.Left - original.Left), Is.LessThanOrEqualTo(2));
        Assert.That(Math.Abs(final.Top - original.Top), Is.LessThanOrEqualTo(2));
        Assert.That(final.Size, Is.EqualTo(original.Size));
        fixture.AssertSavedPosition(final);
        fixture.AssertPng();
        Assert.That(fixture.Timer.Interval, Is.EqualTo(TimeSpan.FromSeconds(3)));
        Assert.That(fixture.Timer.IsEnabled, Is.False);
        Assert.That(fixture.Window.Session.HasLiveSample, Is.False);
    }

    private static Func<string, CancellationToken, Task> PositionDiagnosticCapture(MainWindow window)
    {
        return PositionDiagnosticCapture(new WindowDiagnostics(window));
    }

    private static Func<string, CancellationToken, Task> PositionDiagnosticCapture(WindowDiagnostics diagnostics)
    {
        return typeof(WindowDiagnostics)
            .GetMethod("CheckWindowPositionRecoveryAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, CancellationToken, Task>>(diagnostics);
    }

    private sealed class PositionDiagnostic : IDisposable
    {
        private readonly MetricCaptureDiagnostic _fixture;
        private readonly string _directory;
        private readonly CancellationTokenSource _shutdown = new();
        private readonly Action _close;
        private readonly Action _recover;
        private readonly List<Action> _cleanup = [];
        private Task? _active;
        internal MainWindow Window => _fixture.Window;
        internal DispatcherTimer Timer { get; }
        internal CancellationToken Token => _shutdown.Token;

        internal PositionDiagnostic(string directory)
        {
            _fixture = new MetricCaptureDiagnostic(directory);
            _directory = directory;
            _close = Bind<Action>("CloseWindowPosition");
            _recover = Bind<Action>("RecoverWindowPosition");
            try
            {
                Window.Left = SystemParameters.WorkArea.Left + 20;
                Window.Top = SystemParameters.WorkArea.Top + 20;
                Window.UpdateLayout();
                Bind<Action>("InitializeWindowPosition")();
                Timer = (DispatcherTimer)typeof(MainWindow).GetField("_positionRecoveryTimer",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Window)!;
                Assert.That(Timer.Interval, Is.EqualTo(TimeSpan.FromSeconds(3)));
            }
            catch
            {
                Window.IsClosing = true;
                _close();
                _fixture.Dispose();
                _shutdown.Dispose();
                throw;
            }
        }

        private T Bind<T>(string name) where T : Delegate
        {
            return typeof(MainWindow)
                .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<T>(Window);
        }

        internal Task Start(string? output = null, bool useRealTime = false)
        {
            return _active = useRealTime
                ? PositionDiagnosticCapture(Window)(output ?? _directory, Token)
                : RunWithControlledRecoveryAsync(diagnostic =>
                    PositionDiagnosticCapture(diagnostic)(output ?? _directory, Token));
        }

        internal async Task RunWithControlledRecoveryAsync(Func<WindowDiagnostics, Task> run)
        {
            var clock = new DiagnosticClock();
            var diagnostic = run(new WindowDiagnostics(Window, clock));
            await FlushAsync();
            await AdvanceAsync(500);
            if (diagnostic.IsCompleted)
            {
                await diagnostic;
                return;
            }

            await AdvanceAsync(2700);
            if (diagnostic.IsCompleted)
            {
                await diagnostic;
                return;
            }

            // The second display notification re-arms the three-second timer.
            await RecoverAsync(300);
            await AdvanceAsync(300);
            if (diagnostic.IsCompleted)
            {
                await diagnostic;
                return;
            }

            await RecoverAsync(3000);
            await AdvanceAsync(300);
            await diagnostic;

            async Task AdvanceAsync(int milliseconds)
            {
                clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
                await FlushAsync();
            }

            async Task RecoverAsync(int milliseconds)
            {
                await AdvanceAsync(milliseconds);
                Assert.That(Timer.IsEnabled, Is.True, "A display notification must arm native position recovery.");
                _recover();
            }
        }

        private Task FlushAsync()
        {
            return Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task;
        }

        internal void Cancel()
        {
            _shutdown.Cancel();
        }

        internal DrawingRectangle Bounds()
        {
            Assert.That(ReadPositionRect(new WindowInteropHelper(Window).Handle, out var bounds), Is.True);
            return DrawingRectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        }

        internal void Cleanup(Action action)
        {
            _cleanup.Add(action);
        }

        internal void Flush()
        {
            TestDispatcher.Run(() => FlushAsync());
        }

        internal void Reject(string message)
        {
            var error = Assert.Throws<InvalidOperationException>(() => TestDispatcher.Run(() => Start()));
            Assert.That(error!.Message, Is.EqualTo(message));
            Assert.That(File.Exists(Path.Combine(_directory, "position-recovery.png")), Is.False);
        }

        internal void AssertSavedPosition(DrawingRectangle bounds)
        {
            var screen = Forms.Screen.FromHandle(new WindowInteropHelper(Window).Handle);
            var saved = (WindowPosition?)typeof(MainWindow).GetField("_windowPosition",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Window);
            Assert.That(saved,
                Is.EqualTo(WindowPosition.Capture(screen.DeviceName, screen.WorkingArea,
                    new DrawingPoint(bounds.Left, bounds.Top))));
        }

        internal void AssertPng()
        {
            var path = Path.Combine(_directory, "position-recovery.png");
            using var stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                .Frames.Single();
            var visual = (FrameworkElement)Window.Content;
            Assert.That(frame.PixelWidth, Is.EqualTo((int)Math.Ceiling(visual.ActualWidth)));
            Assert.That(frame.PixelHeight, Is.EqualTo((int)Math.Ceiling(visual.ActualHeight)));
            var directory = TestContext.Parameters.Get("PositionDiagnosticArtifactDirectory", "");
            if (directory.Length == 0) return;
            Directory.CreateDirectory(directory);
            using var copy = File.Create(Path.Combine(directory, "position-recovery.png"));
            stream.Position = 0;
            stream.CopyTo(copy);
        }

        public void Dispose()
        {
            foreach (var cleanup in _cleanup.AsEnumerable().Reverse()) cleanup();
            Window.IsClosing = true;
            _shutdown.Cancel();
            _close();
            if (_active is { IsCompleted: false })
                try
                {
                    TestDispatcher.Run(() => _active);
                }
                catch (OperationCanceledException)
                {
                }

            TestDispatcher.Run(() => Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task);
            Assert.That(Timer.IsEnabled, Is.False);
            _fixture.Dispose();
            _shutdown.Dispose();
        }
    }
}