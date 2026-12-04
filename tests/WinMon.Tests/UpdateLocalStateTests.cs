using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using NUnit.Framework;
using WinMon.Updates;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
public sealed class UpdateLocalStateTests
{
    [Test]
    public async Task InstallerPruningKeepsYoungAndUnrelatedEntries()
    {
        var root = Directory.CreateTempSubdirectory("WinMon-prune-fixture-");
        try
        {
            var old = root.CreateSubdirectory(Guid.NewGuid().ToString("N"));
            var mixed = root.CreateSubdirectory(Guid.NewGuid().ToString("N"));
            var unowned = root.CreateSubdirectory("unrelated");
            var removed = FixtureFile(old, "WinMon-Cli-5.0.0-Setup-x64.exe", true);
            var removedFromMixed = FixtureFile(mixed, "WinMon-Cli-5.0.1-Setup-x64.exe", true);
            var young = FixtureFile(mixed, "WinMon-Cli-5.1.0-Setup-x64.exe", false);
            var other = FixtureFile(mixed, "WinMon-Mcp-5.0.0-Setup-x64.exe", true);
            var malformed = FixtureFile(mixed, "WinMon-Cli-unversioned-Setup-x64.exe", true);
            var outside = FixtureFile(unowned, "WinMon-Cli-5.0.0-Setup-x64.exe", true);
            using var handler = new NoRelease();
            var code = await ToolUpdateCommand.RunAsync(ToolUpdateProduct.Cli, ToolUpdateAction.Install,
                TextWriter.Null, TextWriter.Null, CancellationToken.None, new ToolUpdateDependencies
                {
                    Handler = handler, PublicKey = "", StagingRoot = root.FullName,
                    StartInstaller = _ => throw new AssertionException("The check must not launch an installer.")
                });
            var enabled = UpdatePolicy.GitHubUpdatesEnabled;
            Assert.Multiple(() =>
            {
                Assert.That(code, Is.EqualTo(enabled ? 0 : 1));
                Assert.That(handler.Calls, Is.EqualTo(enabled ? 1 : 0));
                Assert.That(File.Exists(removed), Is.EqualTo(!enabled));
                Assert.That(Directory.Exists(old.FullName), Is.EqualTo(!enabled));
                Assert.That(File.Exists(removedFromMixed), Is.EqualTo(!enabled));
                Assert.That(File.Exists(young) && File.Exists(other) && File.Exists(malformed) && File.Exists(outside),
                    Is.True);
            });
        }
        finally
        {
            root.Delete(true);
        }
    }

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

    private static string FixtureFile(DirectoryInfo folder, string name, bool old)
    {
        var path = Path.Combine(folder.FullName, name);
        File.WriteAllText(path, "owned test file");
        if (old) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-9));
        return path;
    }

    private sealed class NoRelease : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}