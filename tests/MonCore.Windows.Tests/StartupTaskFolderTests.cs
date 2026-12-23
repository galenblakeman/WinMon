using System.Runtime.InteropServices;
using System.Xml;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class StartupTaskFolderTests
{
    private const string Logon =
        "<Task><Triggers><LogonTrigger/></Triggers><Actions><Exec><Command>app.exe</Command></Exec></Actions></Task>";

    [Test]
    public void ReadFolder_CollectsTasksFromEveryFolder()
    {
        var entries = new List<WindowsStartupRegistration>();
        var root = new Folder([new("first", Logon)], [new Folder([new("second", Logon)], [])]);
        bool complete = WindowsStartupTasks.ReadFolder(root, entries);
        Assert.That(complete, Is.True);
        Assert.That(entries.Select(entry => entry.Name), Is.EqualTo(new[] { "first", "second" }));
    }

    [Test]
    public void ReadFolder_KeepsReadableTasksWhenOthersFail()
    {
        Exception[] failures =
        [
            new COMException(), new UnauthorizedAccessException(), new IOException(), new XmlException(),
            new InvalidCastException(), new ArgumentException()
        ];
        foreach (var failure in failures)
        {
            var entries = new List<WindowsStartupRegistration>();
            var root = new Folder([new("broken", Logon) { Failure = failure }, new("kept", Logon)],
                [new Folder([], []) { TasksFailure = failure }, new Folder([new("child", Logon)], []) { FoldersFailure = failure }]);
            bool complete = WindowsStartupTasks.ReadFolder(root, entries);
            Assert.That(complete, Is.False, failure.GetType().Name);
            Assert.That(entries.Select(entry => entry.Name), Is.EqualTo(new[] { "kept", "child" }));
        }
    }

    [Test]
    public void ReadFolder_ReportsAnUnexpectedShapeAndPropagatesOtherErrors()
    {
        bool complete = WindowsStartupTasks.ReadFolder(new object(), []);
        Assert.That(complete, Is.False);
        Assert.Throws<InvalidOperationException>(() => WindowsStartupTasks.ReadFolder(
            new Folder([], []) { TasksFailure = new InvalidOperationException() }, []));
    }

    // Public because the late-bound calls in WindowsStartupTasks can only see public members.
    public sealed class Folder(StartupTask[] tasks, Folder[] folders)
    {
        internal Exception? TasksFailure { get; init; }
        internal Exception? FoldersFailure { get; init; }
        public StartupTask[] GetTasks(int _) => TasksFailure is null ? tasks : throw TasksFailure;
        public Folder[] GetFolders(int _) => FoldersFailure is null ? folders : throw FoldersFailure;
    }

    public sealed class StartupTask(string name, string xml)
    {
        internal Exception? Failure { get; init; }
        public string Name => name;
        public string Path => @"\" + name;
        public bool Enabled => true;
        public string Xml => Failure is null ? xml : throw Failure;
    }
}
