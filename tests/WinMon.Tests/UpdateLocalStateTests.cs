using System.Diagnostics;
using System.IO;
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
        var saved = UpdateRuntime.ResultForFixture;
        using var capture = new StringWriter();
        using var listener = new TextWriterTraceListener(capture);
        Trace.Listeners.Add(listener);
        try
        {
            var token = Guid.NewGuid().ToString("N");
            UpdateRuntime.ResultForFixture = (token, saved.Directory);
            UpdateRuntime.SignalReady();
            listener.Flush();
            if (UpdatePolicy.GitHubUpdatesEnabled)
                Assert.That(capture.ToString(), Does.Contain("WinMon update ready signal"));
            else
                Assert.That(capture.ToString(), Is.Empty);
            Assert.That(UpdateRuntime.ResultForFixture.Token, Is.EqualTo(token));
        }
        finally
        {
            UpdateRuntime.ResultForFixture = saved;
            Trace.Listeners.Remove(listener);
        }
    }
}