using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
public sealed class UsageQueryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 18, 0, 0, TimeSpan.Zero);

    [Test]
    public void Select_UsesUsageColumnOrderAndNameForTies()
    {
        AppUsage[] apps =
        [
            App("b", 100, 5, null, 1),
            App("a", 100, 9, 2, 3, 1),
            App("c", 300, 1, 1, 2, 2,
                lastActive: new SampleKey(1, Now))
        ];

        Assert.Multiple(() =>
        {
            Assert.That(Names(0), Is.EqualTo(["c", "a", "b"]));
            Assert.That(Names(1), Is.EqualTo(["a", "b", "c"]));
            Assert.That(Names(2), Is.EqualTo(["a", "c", "b"]));
            Assert.That(Names(3), Is.EqualTo(["a", "c", "b"]));
            Assert.That(Names(4), Is.EqualTo(["c", "a", "b"]));
        });

        string[] Names(int sort)
        {
            return
            [
                .. UsageQuery.Select(apps, sort, "", false, 0, app => app.Name)
                    .Select(app => app.Name)
            ];
        }
    }

    [Test]
    public void Select_FiltersBeforeTopAndMatchesDisplayNameAndPath()
    {
        AppUsage[] apps =
        [
            App("worker", 900) with { ImagePath = @"C:\Tools\worker.exe" },
            App("chrome", 500, isApp: true) with { AppName = "Google Chrome" },
            App("code", 400, isApp: true) with { ImagePath = @"C:\Apps\code.exe" },
            App("edge", 300, isApp: true)
        ];

        Assert.Multiple(() =>
        {
            Assert.That(Names("", true, 2), Is.EqualTo(["chrome", "code"]));
            Assert.That(Names("google", false, 5), Is.EqualTo(["chrome"]));
            Assert.That(Names(@"c:\apps", false, 5), Is.EqualTo(["code"]));
            Assert.That(Names("", false, 0), Has.Length.EqualTo(4));
        });

        string[] Names(string filter, bool appsOnly, int top)
        {
            return
            [
                .. UsageQuery.Select(apps, 0, filter, appsOnly,
                    top, app => app.AppName.Length > 0 ? app.AppName : app.Name).Select(app => app.Name)
            ];
        }
    }

    [Test]
    public void LifetimeTiesUseRunningCountBeforeDisplayName()
    {
        AppUsage[] apps =
            [App("alpha", lifetimes: 2), App("zulu", lifetimes: 2, running: 1), App("beta", lifetimes: 3)];

        var selected = UsageQuery.Select(apps, 3, "", false, 0, app => app.Name);

        Assert.That(selected.Select(app => app.Name), Is.EqualTo(new[] { "beta", "zulu", "alpha" }));
    }

    [Test]
    public void ObservedZeroGpuUsageRanksAboveMissingGpuUsage()
    {
        AppUsage[] apps = [App("alpha"), App("zulu", gpu: 0)];

        var selected = UsageQuery.Select(apps, 2, "", false, 0, app => app.Name);

        Assert.That(selected.Select(app => app.Name), Is.EqualTo(new[] { "zulu", "alpha" }));
    }

    [Test]
    public void LastActiveSortUsesWallTimeRatherThanRebasedMonotonicTime()
    {
        AppUsage[] apps =
        [
            App("alpha", lastActive: new SampleKey(1000, Now.AddSeconds(-1))),
            App("zulu", lastActive: new SampleKey(1, Now)), App("beta")
        ];

        var selected = UsageQuery.Select(apps, 4, "", false, 0, app => app.Name);

        Assert.That(selected.Select(app => app.Name), Is.EqualTo(new[] { "zulu", "alpha", "beta" }));
    }

    private static AppUsage App(string name, long cpu = 0, double io = 0, double? gpu = null, int lifetimes = 1,
        int running = 0, bool isApp = false, SampleKey? lastActive = null)
    {
        return new AppUsage(name, name, "", "", "", cpu, io, gpu, lifetimes, running, isApp, lastActive);
    }
}