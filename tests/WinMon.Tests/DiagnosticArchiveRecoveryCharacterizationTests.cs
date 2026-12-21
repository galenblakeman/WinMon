using System.Reflection;
using System.Text;
using System.Windows;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Diagnostics;
using WinMon.Preferences;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    private static readonly Func<string, CancellationToken, Task> RecoverArchiveDiagnostic = typeof(WindowDiagnostics)
        .GetMethod("ValidateArchiveRecoveryAsync", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<string, CancellationToken, Task>>();

    private const string InvalidDiagnosticArchive = "{\"SchemaVersion\":2,\"TimeZoneId\":\"UTC\",\"Days\":[]}";

    private const string ArchiveRecoverySuccess =
        "Invalid and oversized archives allowed recording; rejected loads and writes preserved existing files.";

    [Test]
    [Category("Integration")]
    public void ArchiveRecoveryRepeatsPreserveRejectedInputsAndReleaseAllFixtureLocks()
    {
        using var ui = new UpdateUi(_directory, true);
        var output = Path.Combine(_directory, "archive-diagnostic");
        for (var attempt = 0; attempt < 2; attempt++)
        {
            InvokeArchiveRecovery(output);
            AssertArchiveRecoveryOutputs(output);
            Assert.That(File.ReadAllText(Path.Combine(output, "archive-recovery-passed.txt")),
                Is.EqualTo(ArchiveRecoverySuccess));
            Assert.That(Directory.GetFiles(output, "*.tmp", SearchOption.AllDirectories), Is.Empty);
        }
    }

    private static PreferenceStore ArchiveDiagnosticStore(string output, string folder)
    {
        return new PreferenceStore(Path.Combine(output, folder, "settings.json"));
    }

    private static void InvokeArchiveRecovery(string output, CancellationToken token = default)
    {
        var before = Application.Current.Windows.Cast<Window>().ToArray();
        try
        {
            TestDispatcher.Run(() => RecoverArchiveDiagnostic(output, token));
        }
        finally
        {
            var remaining = Application.Current.Windows.Cast<Window>().Except(before).ToArray();
            foreach (var window in remaining.OfType<MainWindow>()) window.CloseForFixture();
            Assert.That(remaining, Is.Empty, "The diagnostic must close every fixture on success and failure.");
        }
    }

    private static void AssertArchiveRecoveryOutputs(string output)
    {
        AssertRejectedDiagnosticArchive(output, false);
        AssertRejectedDiagnosticArchive(output, true);
        var store = ArchiveDiagnosticStore(output, "rejected-write");
        var load = UsageArchive.LoadAsync(store.UsageArchivePath);
        TestDispatcher.Run(() => load);
        var archive = load.GetAwaiter().GetResult();
        Assert.That(archive.Export().Days, Is.Empty,
            "The rejected infinite GPU total must not replace the saved empty archive.");
        using var archiveFile = File.Open(store.UsageArchivePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var writerLock = File.Open(store.UsageArchivePath + ".lock", FileMode.Open, FileAccess.ReadWrite,
            FileShare.None);
    }

    private static void AssertRejectedDiagnosticArchive(string output, bool oversized)
    {
        var store = ArchiveDiagnosticStore(output, oversized ? "oversized-archive" : "invalid-archive");
        var bytes = File.ReadAllBytes(store.UsageArchivePath);
        if (oversized)
        {
            Assert.That(bytes.LongLength, Is.EqualTo(UsageArchive.MaximumFileBytes + 1));
            Assert.That(bytes.All(value => value == 0), Is.True);
        }
        else
        {
            Assert.That(bytes, Is.EqualTo(Encoding.UTF8.GetBytes(InvalidDiagnosticArchive)));
        }

        using var archiveFile = File.Open(store.UsageArchivePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var writerLock = File.Open(store.UsageArchivePath + ".lock", FileMode.Open, FileAccess.ReadWrite,
            FileShare.None);
    }
}