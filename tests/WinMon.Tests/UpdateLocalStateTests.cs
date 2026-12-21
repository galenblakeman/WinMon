using System.Diagnostics;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using WinMon.Updates;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
public sealed class UpdateLocalStateTests
{
    [Test]
    public void MissingReadinessEventReturnsWithoutTouchingTransactions()
    {
        var field = typeof(UpdateRuntime).GetField("_resultToken", BindingFlags.Static | BindingFlags.NonPublic)!;
        var saved = field.GetValue(null);
        using var capture = new StringWriter();
        using var listener = new TextWriterTraceListener(capture);
        Trace.Listeners.Add(listener);
        try
        {
            var token = Guid.NewGuid().ToString("N");
            field.SetValue(null, token);
            UpdateRuntime.SignalReady();
            listener.Flush();
            if (UpdatePolicy.GitHubUpdatesEnabled)
                Assert.That(capture.ToString(), Does.Contain("WinMon update ready signal"));
            else
                Assert.That(capture.ToString(), Is.Empty);
            Assert.That(field.GetValue(null), Is.EqualTo(token));
        }
        finally
        {
            field.SetValue(null, saved);
            Trace.Listeners.Remove(listener);
        }
    }
}