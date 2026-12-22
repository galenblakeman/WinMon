using System.Reflection;
using NUnit.Framework;
using WinMon.Diagnostics;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [Category("Integration")]
    public void TitleBarDiagnosticAcceptsAnOwnedWindowWithoutChangingBoundsOrStartingSampling()
    {
        using var fixture = new MetricCaptureDiagnostic(_directory);
        var window = fixture.Window;
        var before = (window.Left, window.Top, window.Width, window.Height, window.CompactMode, window.Topmost);
        var check = typeof(WindowDiagnostics).GetMethod("ValidateTitleBar",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action>(new WindowDiagnostics(window));
        Assert.DoesNotThrow(check);
        Assert.That((window.Left, window.Top, window.Width, window.Height, window.CompactMode, window.Topmost),
            Is.EqualTo(before));
        Assert.That(window.Session.HasLiveSample, Is.False);
    }
}