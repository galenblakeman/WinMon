using System.IO.Compression;
using System.Text;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
public sealed class AppTrafficArchiveTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 22, 0, 0, TimeSpan.Zero);

    [Test]
    public void Add_TotalsAppsPerHourAndKeepsUnobservedHoursAbsent()
    {
        var archive = new AppTrafficArchive(StringComparer.OrdinalIgnoreCase);
        archive.Add(Start.AddSeconds(2), 2, false, [App(@"C:\a.exe", 100, 10)]);
        archive.Add(Start.AddSeconds(4), 2, false, [App(@"C:\A.EXE", 50, 5), App(@"C:\b.exe", 0, 0)]);
        archive.Add(Start.AddHours(2).AddSeconds(2), 2, true, [App(@"C:\b.exe", 7, 1)]);

        var hours = archive.Snapshot().Hours;
        var period = archive.Query(Start, Start.AddHours(3));
        Assert.Multiple(() =>
        {
            Assert.That(hours.Select(hour => hour.StartUtc), Is.EqualTo(new[] { Start, Start.AddHours(2) }));
            Assert.That(hours[0].Apps.Single(), Is.EqualTo(App(@"C:\a.exe", 150, 15)));
            Assert.That(hours[0].ObservedSeconds, Is.EqualTo(4));
            Assert.That(hours[1].Incomplete, Is.True);
            Assert.That(period.Hours, Is.EqualTo(2), "The empty hour between them stays unobserved.");
            Assert.That(period.Timeline.Select(hour => hour.StartUtc), Is.EqualTo(new[] { Start, Start.AddHours(2) }));
            Assert.That(period.Timeline[1].Apps.Single(), Is.EqualTo(App(@"C:\b.exe", 7, 1)));
            Assert.That(period.IncompleteHours, Is.EqualTo(1));
            Assert.That(period.ObservedSeconds, Is.EqualTo(6));
            Assert.That(period.Apps.Select(app => app.Key), Is.EqualTo(new[] { @"C:\a.exe", @"C:\b.exe" }));
        });
    }

    [Test]
    public void Add_IntervalEndingOnTheHourBelongsToThePreviousHour()
    {
        var archive = new AppTrafficArchive();
        archive.Add(Start, 2, false, [App("a", 1, 0)]);
        Assert.That(archive.Snapshot().Hours.Single().StartUtc, Is.EqualTo(Start.AddHours(-1)));
    }

    [Test]
    public void Snapshot_KeepsTheBusiestHundredAndFoldsTheRestIntoOtherApps()
    {
        var archive = new AppTrafficArchive();
        archive.Add(Start.AddSeconds(2), 2, false,
            Enumerable.Range(1, AppTrafficArchive.AppsPerHour + 5).Select(index => App($"app{index}", index, 1)));
        var apps = archive.Snapshot().Hours.Single().Apps;
        Assert.Multiple(() =>
        {
            Assert.That(apps, Has.Length.EqualTo(AppTrafficArchive.AppsPerHour + 1));
            Assert.That(apps[0].Key, Is.EqualTo("app105"));
            Assert.That(apps[^1], Is.EqualTo(new AppTrafficApp(AppTrafficArchive.OtherAppsKey, "", 1 + 2 + 3 + 4 + 5, 5)));
        });
    }

    [Test]
    public void Add_DropsHoursOlderThanSevenDays()
    {
        var archive = new AppTrafficArchive();
        archive.Add(Start.AddSeconds(2), 2, false, [App("old", 1, 1)]);
        archive.Add(Start.AddHours(AppTrafficArchive.RetainedHours - 1).AddSeconds(2), 2, false, [App("new", 1, 1)]);
        Assert.That(archive.Snapshot().Hours, Has.Length.EqualTo(2));
        archive.Add(Start.AddHours(AppTrafficArchive.RetainedHours).AddSeconds(2), 2, false, [App("new", 1, 1)]);
        Assert.That(archive.Snapshot().Hours.Select(hour => hour.Apps.Single().Key), Is.EqualTo(new[] { "new", "new" }));
    }

    [Test]
    public void Add_IgnoresInvalidIntervalsAndNegativeCounters()
    {
        var archive = new AppTrafficArchive();
        archive.Add(Start.AddSeconds(2), 0, false, [App("a", 1, 1)]);
        archive.Add(Start.AddSeconds(2), double.NaN, false, [App("a", 1, 1)]);
        archive.Add(Start.AddSeconds(2), 2, false, [App("a", -1, 1)]);
        var hour = archive.Snapshot().Hours.Single();
        Assert.Multiple(() =>
        {
            Assert.That(hour.ObservedSeconds, Is.EqualTo(2));
            Assert.That(hour.Apps, Is.Empty);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task SaveAndLoad_RoundTripsAndRejectsInvalidFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json.gz");
        try
        {
            var archive = new AppTrafficArchive();
            archive.Add(Start.AddSeconds(2), 2, true, [App(@"C:\a.exe", 9, 3)]);
            await AppTrafficArchive.SaveAsync(path, archive.Snapshot());
            var restored = await AppTrafficArchive.LoadAsync(path);
            Assert.That(restored.Snapshot(), Is.EqualTo(archive.Snapshot()).Using<AppTrafficArchiveState>(Same));

            await WriteCompressed(path, """{"SchemaVersion":2,"Hours":[]}""");
            Assert.That(async () => await AppTrafficArchive.LoadAsync(path), Throws.TypeOf<InvalidDataException>());
            await WriteCompressed(path,
                """{"SchemaVersion":1,"Hours":[{"StartUtc":"2026-12-20T22:30:00+00:00","ObservedSeconds":2,"Incomplete":false,"Apps":[]}]}""");
            Assert.That(async () => await AppTrafficArchive.LoadAsync(path), Throws.TypeOf<InvalidDataException>());
            await WriteCompressed(path, "not json");
            Assert.That(async () => await AppTrafficArchive.LoadAsync(path), Throws.TypeOf<InvalidDataException>());
            Assert.That((await AppTrafficArchive.LoadAsync(path + ".missing")).Snapshot().Hours, Is.Empty);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static bool Same(AppTrafficArchiveState left, AppTrafficArchiveState right) =>
        left.SchemaVersion == right.SchemaVersion && left.Hours.Length == right.Hours.Length &&
        left.Hours.Zip(right.Hours).All(pair => pair.First.StartUtc == pair.Second.StartUtc &&
                                                 pair.First.ObservedSeconds == pair.Second.ObservedSeconds &&
                                                 pair.First.Incomplete == pair.Second.Incomplete &&
                                                 pair.First.Apps.SequenceEqual(pair.Second.Apps));

    private static async Task WriteCompressed(string path, string json)
    {
        await using var file = File.Create(path);
        await using var compressed = new GZipStream(file, CompressionLevel.Fastest);
        await compressed.WriteAsync(Encoding.UTF8.GetBytes(json));
    }

    private static AppTrafficApp App(string key, long received, long sent) =>
        new(key, Path.GetFileName(key), received, sent);
}
