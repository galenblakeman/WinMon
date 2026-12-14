using System.ComponentModel;
using System.Diagnostics;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

[TestFixture]
public sealed class ServiceSetupBatchTests
{
    [Test]
    public async Task ConcurrentServiceUpdates_ShareOneApprovalAndPreserveEachRequest()
    {
        var approvals = 0;
        var requests = new List<ServiceSetupLaunchRequest>();
        var batch = new ServiceSetupBatch(async (_, token) =>
        {
            approvals++;
            await Task.Delay(20, token);
        }, (request, _) =>
        {
            ServiceSetupBatchWire.Validate(request);
            requests.Add(request);
            return Task.FromResult(new SetupHelperProcess(Environment.ProcessId));
        });
        await ServiceSetupBatch.RunAsync(async () =>
        {
            var network = Start("network");
            var sensor = Start("sensor");
            var collection = Start("collection");
            using var networkProcess = await network;
            using var sensorProcess = await sensor;
            using var collectionProcess = await collection;
        }, batch);
        Assert.Multiple(() =>
        {
            Assert.That(approvals, Is.EqualTo(1));
            Assert.That(requests.Select(r => r.Service), Is.EqualTo(new[] { "network", "sensor", "collection" }));
            Assert.That(requests.Select(r => r.Token).Distinct().Count(), Is.EqualTo(1));
            Assert.That(requests.Select(r => r.ChildToken).Distinct().Count(), Is.EqualTo(3));
            Assert.That(requests.Select(r => r.Directory).Distinct().Count(), Is.EqualTo(3));
        });
    }

    [Test]
    public async Task DeclinedApproval_DoesNotPromptAgainForRemainingServices()
    {
        var approvals = 0;
        var launches = 0;
        var batch = new ServiceSetupBatch((_, _) =>
        {
            approvals++;
            return Task.FromException(new Win32Exception(1223));
        }, (_, _) => { launches++; throw new AssertionException("A declined batch cannot launch a child."); });
        await ServiceSetupBatch.RunAsync(() =>
        {
            Assert.ThrowsAsync<Win32Exception>(async () => { using var child = await Start("network"); });
            Assert.ThrowsAsync<InvalidOperationException>(async () => { using var child = await Start("sensor"); });
            Assert.ThrowsAsync<InvalidOperationException>(async () => { using var child = await Start("collection"); });
            return Task.CompletedTask;
        }, batch);
        Assert.That((approvals, launches), Is.EqualTo((1, 0)));
    }

    [Test]
    public async Task NoRequiredServiceUpdate_DoesNotRequestApproval()
    {
        var batch = new ServiceSetupBatch((_, _) => throw new AssertionException("Unexpected UAC request."));
        await ServiceSetupBatch.RunAsync(() => Task.CompletedTask, batch);
    }

    [Test]
    public void ProcessIdentity_RejectsMismatchedCreationTime()
    {
        Assert.Throws<UnauthorizedAccessException>(() => new SetupHelperProcess(Environment.ProcessId, 1));
    }

    [Test]
    public async Task ProcessWait_CancellationDoesNotTerminateProcess()
    {
        using var process = new SetupHelperProcess(Environment.ProcessId);
        using var token = new CancellationTokenSource();
        token.Cancel();
        Assert.ThrowsAsync<TaskCanceledException>(() => process.WaitForExitAsync(token.Token));
        Assert.That(process.HasExited, Is.False);
        await Task.CompletedTask;
    }

    private static Task<SetupHelperProcess> Start(string service)
    {
        var (endpoint, _) = ServiceSetupBatchWire.Describe(service);
        return ServiceSetupBatch.StartAsync(new ProcessStartInfo(endpoint.SetupExecutableName)
        {
            WorkingDirectory = Path.Combine(Path.GetTempPath(), "WinMon.Tests." + service)
        }, service, endpoint.SetupPipePrefix + Guid.NewGuid().ToString("N"),
            Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            "Setup failed.", CancellationToken.None);
    }
}
