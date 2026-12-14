using NUnit.Framework;

namespace WinMon.Tests;

[TestFixture]
public sealed class CollectionInstallerTests
{
    [Test]
    public async Task UnsupportedBuildDoesNotInvokeSetup()
    {
        var called = false;
        var result = await App.InstallCollectionServiceAsync(false, (_, _) =>
        {
            called = true;
            return Task.CompletedTask;
        });
        Assert.That(result, Is.EqualTo(1));
        Assert.That(called, Is.False);
    }

    [Test]
    public async Task SuccessWaitsForVerifiedInstallation()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = App.InstallCollectionServiceAsync(true, (operation, _) =>
        {
            Assert.That(operation, Is.EqualTo("install"));
            return ready.Task;
        });
        Assert.That(result.IsCompleted, Is.False);
        ready.SetResult();
        Assert.That(await result, Is.Zero);
    }

    [TestCase("cancel")]
    [TestCase("timeout")]
    [TestCase("failure")]
    public async Task UnsuccessfulSetupReturnsFailure(string kind)
    {
        Exception error = kind switch
        {
            "cancel" => new OperationCanceledException(),
            "timeout" => new TimeoutException(),
            _ => new IOException("Setup failed")
        };
        Assert.That(await App.InstallCollectionServiceAsync(true, (_, _) => Task.FromException(error)),
            Is.EqualTo(1));
    }
}
