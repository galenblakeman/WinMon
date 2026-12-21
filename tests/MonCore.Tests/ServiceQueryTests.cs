using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
public sealed class ServiceQueryTests
{
    private static readonly ProcessUsage Worker = new(4242, 1, "worker.exe", 0);

    private static readonly ServiceGroup[] Groups =
    [
        Group("b", new ServiceObservation("Bravo", "Bravo service", 4, 10, 0)),
        Group("a", new ServiceObservation("Alpha", "Alpha service", 4, 11, 0)) with { Processes = [Worker] },
        Group("c", new ServiceObservation("Charlie", "Charlie service", 1, 0, 0))
    ];

    private static readonly ServiceRanking Ranking = new(new Dictionary<string, ServiceMetrics>
    {
        ["a"] = new(5, 100, 1), ["b"] = new(5, 300, 9)
    }, new Dictionary<(int, long), ServiceMetrics>(), 1);

    [Test]
    public void Select_OrdersByColumnThenDisplayName()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Keys(0), Is.EqualTo(["a", "b", "c"]), "Equal CPU falls back to the display name.");
            Assert.That(Keys(1), Is.EqualTo(["b", "a", "c"]));
            Assert.That(Keys(2), Is.EqualTo(["b", "a", "c"]));
            Assert.That(Keys(3), Is.EqualTo(["a", "b", "c"]));
        });

        string[] Keys(int sort) => [.. ServiceQuery.Select(Groups, Ranking, sort, "").Select(group => group.Key)];
    }

    [Test]
    public void Select_FiltersByStatusNamesAndOptionallyProcesses()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Keys("", 1), Is.EqualTo(["a", "b"]));
            Assert.That(Keys("", 2), Is.EqualTo(["c"]));
            Assert.That(Keys(" charlie SERVICE "), Is.EqualTo(["c"]));
            Assert.That(Keys("brav"), Is.EqualTo(["b"]));
            Assert.That(Keys("worker"), Is.EqualTo(["a"]));
            Assert.That(Keys("4242"), Is.EqualTo(["a"]));
            Assert.That(Keys("worker", matchProcesses: false), Is.Empty);
        });

        string[] Keys(string filter, int status = 0, bool matchProcesses = true) =>
        [
            .. ServiceQuery.Select(Groups, Ranking, 0, filter, status, matchProcesses).Select(group => group.Key)
        ];
    }

    private static ServiceGroup Group(string key, ServiceObservation service)
    {
        return new ServiceGroup(key, [service], null, []);
    }
}
