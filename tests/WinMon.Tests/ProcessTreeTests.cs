using System.ComponentModel;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

[TestFixture]
public sealed class ProcessTreeTests
{
    private static readonly ProcessUsage Shell = Process(100, 10, 0, "shell");
    private static readonly ProcessUsage Editor = Process(200, 20, 100, "editor");
    private static readonly ProcessUsage Worker = Process(300, 30, 200, "worker");
    private static readonly ProcessUsage Player = Process(400, 40, 100, "player");
    private static readonly ProcessUsage Orphan = Process(500, 5, 200, "orphan");

    [Test]
    public void BranchesFollowTheirBusiestMemberAndIgnoreAReusedParentId()
    {
        // The orphan is older than the process that now has its parent's PID.
        var rows = ProcessTree.Build([Worker, Orphan, Player, Shell, Editor]);

        Assert.That(rows.Select(row => (row.Usage.Name, row.Depth, row.HasChildren, row.Parent?.Name)), Is.EqualTo(
            new (string, int, bool, string?)[]
            {
                ("shell", 0, true, null), ("editor", 1, true, "shell"), ("worker", 2, false, "editor"),
                ("player", 1, false, "shell"), ("orphan", 0, false, null)
            }));
    }

    [Test]
    public void FilterKeepsParentsOfMatchesAndCollapseHidesChildren()
    {
        ProcessUsage[] all = [Worker, Orphan, Player, Shell, Editor];

        Assert.That(ProcessTree.Build(all, process => process.Name == "worker").Select(row => row.Usage.Name),
            Is.EqualTo(new[] { "shell", "editor", "worker" }));
        Assert.That(ProcessTree.Build(all, collapsed: new HashSet<(int, long)> { (200, 20) })
                .Select(row => row.Usage.Name),
            Is.EqualTo(new[] { "shell", "editor", "player", "orphan" }));
    }

    [Test]
    public void SubtreeListsOnlyTheRootAndItsLiveDescendants()
    {
        ProcessUsage[] all = [Worker, Orphan, Player, Shell, Editor];

        Assert.That(ProcessTree.Subtree(Editor, all).Select(row => (row.Usage.Name, row.Depth)),
            Is.EqualTo(new[] { ("editor", 0), ("worker", 1) }));
        Assert.That(ProcessTree.Subtree(Editor with { CreationTicks = 21 }, all), Is.Empty);
    }

    [Test]
    public void TreeWithWinMonOrAnUnidentifiedMemberCannotBeEnded()
    {
        Assert.That(ProcessTerminator.CaptureTree(Shell, true, [Shell, Editor, Worker]).Select(row => row.Usage),
            Is.EqualTo(new[] { Shell, Editor, Worker }));
        Assert.That(ProcessTerminator.CaptureTree(Shell, false, [Shell, Editor, Worker]), Is.Empty);
        var winMon = Process(Environment.ProcessId, 50, 200, "WinMon");
        Assert.That(ProcessTerminator.CaptureTree(Shell, true, [Shell, Editor, winMon]), Is.Empty);
        Assert.That(ProcessTerminator.CaptureTree(Player, true, [Shell, Player, winMon, Editor]), Has.Length.EqualTo(1));
    }

    [Test]
    public void CriticalAndUnreadableMembersBlockTheTreeWithoutEndingAnything()
    {
        var targets = new Dictionary<int, FakeTarget>
        {
            [100] = new(10), [200] = new(20) { IsCritical = true }, [300] = new(31) { IsCritical = true }
        };

        var blocking = ProcessTerminator.BlockingMembers([Shell, Editor, Worker, Player],
            pid => targets.TryGetValue(pid, out var target) ? target : throw new Win32Exception(5));

        Assert.That(blocking, Is.EqualTo(new[] { Editor, Player }),
            "A reused PID must not count as the listed process.");
        Assert.That(targets.Values.All(target => target is { Ended: false, Disposed: true }), Is.True);
    }

    [Test]
    public void EndingATreeRechecksEachIdentity()
    {
        var targets = new Dictionary<int, FakeTarget> { [100] = new(10), [200] = new(99), [300] = new(30) };

        var errors = ProcessTerminator.EndAll([Shell, Editor, Worker], pid => targets[pid]);

        Assert.That(targets.Where(pair => pair.Value.Ended).Select(pair => pair.Key), Is.EqualTo(new[] { 100, 300 }));
        Assert.That(errors.Single(), Does.Contain("PID 200"));
    }

    [Test]
    [NUnit.Framework.Category("Integration")]
    public void Native_EndsAStartedProcessAndItsChild()
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        using var root = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = Path.Combine(system, "cmd.exe"), Arguments = "/d /c ping.exe -n 60 127.0.0.1 >nul",
            WorkingDirectory = system, UseShellExecute = false, CreateNoWindow = true
        })!;
        try
        {
            using var source = new WindowsFrameSource();
            ProcessTreeRow[] tree = [];
            var usage = new ProcessUsage(root.Id, root.StartTime.ToUniversalTime().ToFileTimeUtc(), "cmd", 0);
            for (var attempt = 0; attempt < 20 && !tree.Any(row => row.Usage.Name.StartsWith("ping",
                     StringComparison.OrdinalIgnoreCase)); attempt++)
            {
                Thread.Sleep(250);
                tree = ProcessTerminator.CaptureTree(usage, true, source.Capture(new SamplingOptions()).Full.Processes);
            }

            Assert.That(tree, Has.Length.GreaterThan(1), "The child was not found under its parent.");
            var targets = tree.Select(row => row.Usage).ToArray();
            using var child = System.Diagnostics.Process.GetProcessById(
                targets.Single(target => target.Name.StartsWith("ping", StringComparison.OrdinalIgnoreCase)).ProcessId);
            Assert.That(ProcessTerminator.BlockingMembers(targets), Is.Empty);
            Assert.That(ProcessTerminator.EndAll(targets), Is.Empty);
            Assert.That(root.WaitForExit(5000), Is.True);
            Assert.That(child.WaitForExit(5000), Is.True);
        }
        finally
        {
            if (!root.HasExited) root.Kill(true);
        }
    }

    private static ProcessUsage Process(int id, long created, int parent, string name) =>
        new(id, created, name, 0) { ParentProcessId = parent };

    private sealed class FakeTarget(long created) : IProcessTerminationTarget
    {
        public long CreationTicks => created;
        public bool HasExited => false;
        public bool IsCritical { get; init; }
        internal bool Ended { get; private set; }
        internal bool Disposed { get; private set; }
        public void Terminate() => Ended = true;
        public void Dispose() => Disposed = true;
    }
}
