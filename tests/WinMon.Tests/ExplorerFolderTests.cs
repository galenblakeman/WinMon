using System.ComponentModel;
using System.Diagnostics;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
public sealed class ExplorerFolderTests
{
    private string _root = null!;

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("WinMon-explorer-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, true);

    [Test]
    public void OpeningCapturesCreatesTheFolderAndQuotesItForExplorer()
    {
        var folder = Path.Combine(_root, "new captures");
        var starts = new List<ProcessStartInfo>();

        var notices = TestNotices.Capture(() => ExplorerFolder.OpenCaptures(null, folder, starts.Add));

        Assert.That(notices, Is.Empty);
        Assert.That(Directory.Exists(folder), Is.True);
        var start = starts.Single();
        Assert.Multiple(() =>
        {
            Assert.That(start.FileName, Is.EqualTo(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")));
            Assert.That(start.Arguments, Is.EqualTo($"\"{folder}\""));
            Assert.That(start.UseShellExecute, Is.False);
        });
    }

    [Test]
    public void AFolderThatCannotBeCreatedShowsANoticeWithoutStartingExplorer()
    {
        var file = Path.Combine(_root, "occupied");
        File.WriteAllText(file, "");
        var started = false;

        var notices = TestNotices.Capture(() => ExplorerFolder.OpenCaptures(null, file, _ => started = true));

        Assert.That(started, Is.False);
        Assert.That(notices.Single().Title, Is.EqualTo(Strings.AutoCaptureFolder));
        Assert.That(notices.Single().Text, Does.Contain(file));
    }

    [Test]
    public void AnExplorerStartFailureShowsItsMessage()
    {
        var notices = TestNotices.Capture(() => ExplorerFolder.OpenCaptures(null, _root,
            _ => throw new Win32Exception(5, "fixture start failure")));

        Assert.That(notices, Is.EqualTo(new[] { (Strings.AutoCaptureFolder, "fixture start failure") }));
    }
}
