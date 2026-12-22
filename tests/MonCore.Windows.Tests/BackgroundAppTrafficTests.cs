using System.Security.AccessControl;
using System.Security.Principal;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
[NUnit.Framework.Category("Integration")]
public sealed class BackgroundAppTrafficTests
{
    private const string Own = "S-1-5-21-1-2-3-1001";
    private const string Other = "S-1-5-21-1-2-3-1002";
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 13, 30, 0, TimeSpan.Zero);

    [Test]
    public async Task ReadAsync_MergesReadableFilesAndCountsRefusedAndDamagedOnes()
    {
        var root = Directory.CreateTempSubdirectory("WinMon.TrafficRead-");
        var refused = Path.Combine(root.FullName, BackgroundCollection.AppTrafficFileName(Other));
        try
        {
            await Save(Own, Now.AddMinutes(-1), [new(@"C:\a.exe", "a.exe", 100, 10)]);
            await Save(null, Now.AddHours(-2), [new(@"C:\A.EXE", "a.exe", 5, 1), new(@"C:\s.exe", "s.exe", 1, 1)]);
            await Save(Other, Now.AddHours(-1), [new(@"C:\b.exe", "b.exe", 9, 9)]);
            await Save(Own, Now.AddHours(-30), [new(@"C:\old.exe", "old.exe", 1, 1)], "app-traffic-S-1-5-21-9.json.gz");
            File.WriteAllText(Path.Combine(root.FullName, "app-traffic-S-1-5-21-8.json.gz"), "damaged");
            var file = new FileInfo(refused);
            var security = file.GetAccessControl();
            security.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData,
                AccessControlType.Deny));
            file.SetAccessControl(security);

            var read = await BackgroundAppTraffic.ReadAsync(24, Now, CancellationToken.None, root.FullName, Own);
            Assert.Multiple(() =>
            {
                Assert.That(read.OwnRecorded, Is.True);
                Assert.That(read.FilesRead, Is.EqualTo(3));
                Assert.That(read.FilesUnreadable, Is.EqualTo(1));
                Assert.That(read.FilesDamaged, Is.EqualTo(1));
                Assert.That(read.SinceUtc, Is.EqualTo(new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero)));
                Assert.That(read.Period.Apps.Select(app => (app.Key, app.ReceivedBytes)),
                    Is.EqualTo(new[] { (@"C:\a.exe", 105L), (@"C:\s.exe", 1L) }),
                    "The same path merges across files, and hours before the range are left out.");
                Assert.That(read.Period.Hours, Is.EqualTo(1));
                Assert.That(read.Period.Timeline.Select(hour => (hour.StartUtc.Hour,
                        string.Join(",", hour.Apps.Select(app => $"{app.Name}:{app.ReceivedBytes}")))),
                    Is.EqualTo(new[] { (11, "a.exe:5,s.exe:1"), (13, "a.exe:100") }),
                    "Hours stay in order and separate across files.");
            });
        }
        finally
        {
            if (File.Exists(refused))
            {
                var file = new FileInfo(refused);
                var security = file.GetAccessControl();
                security.RemoveAccessRuleAll(new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData,
                    AccessControlType.Deny));
                file.SetAccessControl(security);
            }

            root.Delete(true);
        }

        Task Save(string? sid, DateTimeOffset at, AppTrafficApp[] apps, string? name = null)
        {
            var archive = new AppTrafficArchive();
            archive.Add(at, 2, false, apps);
            return AppTrafficArchive.SaveAsync(
                Path.Combine(root.FullName, name ?? BackgroundCollection.AppTrafficFileName(sid)), archive.Snapshot());
        }
    }

    [TestCase(false, false, false, "backgroundCollectionNotInstalled")]
    [TestCase(true, false, false, "networkServiceNotInstalled")]
    [TestCase(true, true, true, "networkServiceUpdateRequired")]
    [TestCase(true, true, false, null)]
    public void FindRecordingIssue_NamesTheFirstMissingPart(bool collector, bool network, bool outdated, string? issue)
    {
        Assert.That(BackgroundAppTraffic.FindRecordingIssue(collector, network, () => outdated), Is.EqualTo(issue));
    }

    [Test]
    public async Task ReadAsync_WithoutCollectionReportsNothingRecorded()
    {
        var read = await BackgroundAppTraffic.ReadAsync(1, Now, CancellationToken.None,
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), Own);
        Assert.That((read.OwnRecorded, read.FilesRead, read.Period.Apps.Count), Is.EqualTo((false, 0, 0)));
    }
}
