using System.Security.Principal;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.NetworkSetup;

namespace WinMon.CollectionSetup.Tests;

public sealed class CollectionDataClearTests
{
    [Test]
    [Category("Integration")]
    public void ClearDeletesCommittedAndAbandonedSnapshotsButKeepsOtherFiles()
    {
        var root = Directory.CreateTempSubdirectory("WinMon.CollectionClear-");
        var history = new[]
        {
            "resource-trends.json.gz", "recent-history.bin", "health.txt", "health.txt.tmp",
            $"resource-trends.json.gz.{Guid.NewGuid():N}.tmp", $".recent-history.bin.{Guid.NewGuid():N}.tmp",
            "app-traffic-system.json.gz", "app-traffic-S-1-5-21-1-2-3-1001.json.gz",
            $"app-traffic-S-1-5-21-1-2-3-1001.json.gz.{Guid.NewGuid():N}.tmp"
        };
        var retained = new[]
        {
            "notes.tmp", "resource-trends.json.gz.invalid.tmp", ".recent-history.bin.invalid.tmp",
            $"resource-trends.json.gz.{Guid.NewGuid():N}.tmp.bak", "writer.lock", "app-traffic-..json.gz",
            "app-traffic-S-1-5-18.json.gz"
        };
        try
        {
            foreach (var name in history.Concat(retained)) File.WriteAllText(Path.Combine(root.FullName, name), "history");
            var validated = false;
            CollectionData.Clear(root, () => validated = true);
            Assert.Multiple(() =>
            {
                Assert.That(validated, Is.True);
                Assert.That(root.EnumerateFiles().Select(file => file.Name), Is.EquivalentTo(retained));
            });
            CollectionData.Clear(root, () => { });
            Assert.That(root.EnumerateFiles().Select(file => file.Name), Is.EquivalentTo(retained));
        }
        finally { root.Delete(true); }
    }

    [Test]
    [Category("Integration")]
    public void ClearDoesNotDeleteAnythingWhileAWriterHoldsTheLock()
    {
        var root = Directory.CreateTempSubdirectory("WinMon.CollectionClearLock-");
        try
        {
            var archive = Path.Combine(root.FullName, "resource-trends.json.gz");
            File.WriteAllText(archive, "retained history");
            using var writer = new FileStream(Path.Combine(root.FullName, "writer.lock"), FileMode.Create,
                FileAccess.ReadWrite, FileShare.None);
            Assert.That(() => CollectionData.Clear(root, () => { }), Throws.InstanceOf<IOException>());
            Assert.That(File.ReadAllText(archive), Is.EqualTo("retained history"));
        }
        finally { root.Delete(true); }
    }

    [Test]
    [Category("Integration")]
    public void ClearRejectsUntrustedDataBeforeOpeningTheLockOrDeletingFiles()
    {
        var root = Directory.CreateTempSubdirectory("WinMon.CollectionClearAccess-");
        try
        {
            var archive = Path.Combine(root.FullName, "recent-history.bin");
            File.WriteAllText(archive, "retained history");
            Assert.That(() => CollectionData.Clear(root, () => throw new UnauthorizedAccessException()),
                Throws.TypeOf<UnauthorizedAccessException>());
            Assert.That(File.ReadAllText(archive), Is.EqualTo("retained history"));
            Assert.That(File.Exists(Path.Combine(root.FullName, "writer.lock")), Is.False);
        }
        finally { root.Delete(true); }
    }

    [Test]
    [Category("Integration")]
    public void ClearAbsentDataDoesNotCreateADirectory()
    {
        var root = Directory.CreateTempSubdirectory("WinMon.CollectionClearMissing-");
        var missing = new DirectoryInfo(Path.Combine(root.FullName, "missing"));
        try
        {
            CollectionData.Clear(missing, () => Assert.Fail("Missing data needs no access validation."));
            Assert.That(Directory.Exists(missing.FullName), Is.False);
        }
        finally { root.Delete(); }
    }

    [Test]
    public void FixedServiceSidMatchesTheCollectorIdentityWithoutAccountLookup()
    {
        Assert.Multiple(() =>
        {
            Assert.That(BackgroundCollection.ServiceName, Is.EqualTo("WinMonCollection"));
            Assert.That(CollectionData.ServiceSid, Is.EqualTo(new SecurityIdentifier(
                "S-1-5-80-3664829891-3209951180-783559282-1858867247-265989227")));
        });
    }
}
