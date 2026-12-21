using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[NUnit.Framework.Category("Integration")]
public sealed class BackgroundCollectionHealthTests
{
    private const string Timestamp = "2026-12-12T10:00:00.0000000-06:00";

    [TestCase("True", true)]
    [TestCase("False", false)]
    public async Task ReadsTheExactSampleTimestampAndCheckpointState(string status, bool failed)
    {
        using var fixture = new HealthFile();
        File.WriteAllText(fixture.Path, Timestamp + "|" + status);
        var result = await BackgroundCollection.ReadHealthAsync(fixture.Path, CancellationToken.None);
        Assert.That(result, Is.EqualTo((new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.FromHours(-6)), failed)));
    }

    [TestCase("")]
    [TestCase("invalid-date|False")]
    [TestCase(Timestamp + "|unknown")]
    [TestCase(Timestamp + "|False|extra")]
    public async Task MalformedReadingsAreUnavailable(string contents)
    {
        using var fixture = new HealthFile();
        File.WriteAllText(fixture.Path, contents);
        Assert.That(await BackgroundCollection.ReadHealthAsync(fixture.Path, CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task MissingOversizedAndLockedFilesAreUnavailable()
    {
        using var fixture = new HealthFile();
        Assert.That(await BackgroundCollection.ReadHealthAsync(fixture.Path, CancellationToken.None), Is.Null);
        File.WriteAllText(fixture.Path, Timestamp + "|False" + new string(' ', 128));
        Assert.That(await BackgroundCollection.ReadHealthAsync(fixture.Path, CancellationToken.None), Is.Null);
        File.WriteAllText(fixture.Path, Timestamp + "|False");
        using var exclusive = File.Open(fixture.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.That(await BackgroundCollection.ReadHealthAsync(fixture.Path, CancellationToken.None), Is.Null);
    }

    [Test]
    public void CancelledReadPropagatesCancellation()
    {
        using var fixture = new HealthFile();
        File.WriteAllText(fixture.Path, Timestamp + "|False");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var failure = Assert.CatchAsync<OperationCanceledException>(async () =>
            await BackgroundCollection.ReadHealthAsync(fixture.Path, cancellation.Token));
        Assert.That(failure!.CancellationToken, Is.EqualTo(cancellation.Token));
    }

    private sealed class HealthFile : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("WinMon.HealthTests-");
        internal string Path => System.IO.Path.Combine(_directory.FullName, "health.txt");

        public void Dispose()
        {
            File.Delete(Path);
            _directory.Delete();
        }
    }
}
