using System.ComponentModel;
using System.Diagnostics;
using MonCore.Windows.Monitoring;
using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

[TestFixture]
public sealed class ServiceUninstallControllerTests
{
    [Test]
    [NUnit.Framework.Category("Integration")]
    public void MissingServiceIsAbsentUnlessAnOrphanedInstallDirectoryRemains()
    {
        var name = $"WinMon.UninstallTest.{Guid.NewGuid():N}";
        var directory = Directory.CreateTempSubdirectory("WinMon.UninstallTest.");
        var endpoint = ProtectedServiceEndpoints.Collection with
        {
            ServiceName = name,
            InstallDirectoryName = Path.Combine(directory.FullName, "service")
        };
        try
        {
            Assert.That(ProtectedServiceEndpointsPresence.IsPresent(endpoint), Is.False);

            Directory.CreateDirectory(endpoint.InstallDirectory);

            Assert.That(ProtectedServiceEndpointsPresence.IsPresent(endpoint), Is.True);
        }
        finally
        {
            if (Directory.Exists(endpoint.InstallDirectory)) Directory.Delete(endpoint.InstallDirectory);
            directory.Delete();
        }
    }

    [TestCase(false, "uninstall")]
    [TestCase(true, "uninstall-and-clear")]
    public async Task AllServicesUseOneApprovalAndHistoryIsDeletedOnlyByExplicitChoice(bool deleteHistory,
        string collectionOperation)
    {
        var approvals = 0;
        var calls = new List<(string, string)>();
        var batch = new ServiceSetupBatch((_, _) => { approvals++; return Task.CompletedTask; },
            (_, _) => Task.FromResult(new SetupHelperProcess(Environment.ProcessId)));
        var host = new ServiceUninstallHost
        {
            IsPresent = _ => true,
            HistoryExists = () => true,
            RunBatch = action => ServiceSetupBatch.RunAsync(action, batch),
            Remove = async (service, operation, token) =>
            {
                using var process = await Launch(service, token);
                calls.Add((service, operation));
            }
        };
        var result = await ServiceUninstallController.RunAsync(deleteHistory, host: host);
        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Zero);
            Assert.That(approvals, Is.EqualTo(1));
            Assert.That(calls, Is.EqualTo(new[] { ("network", "remove"), ("sensor", "remove"),
                ("collection", collectionOperation) }));
        });
    }

    [TestCase(false, 0)]
    [TestCase(true, 1)]
    public async Task RetainedHistoryWithoutAnInstalledServiceRequiresExplicitDeletion(bool deleteHistory, int expected)
    {
        var calls = new List<string>();
        var host = new ServiceUninstallHost
        {
            IsPresent = _ => false,
            HistoryExists = () => true,
            RunBatch = action => action(),
            Remove = (service, operation, _) =>
            {
                Assert.That((service, operation), Is.EqualTo(("collection", "uninstall-and-clear")));
                calls.Add(service);
                return Task.CompletedTask;
            }
        };
        Assert.That(await ServiceUninstallController.RunAsync(deleteHistory, host: host), Is.Zero);
        Assert.That(calls.Count, Is.EqualTo(expected));
    }

    [Test]
    public async Task NoInstalledComponents_DoesNotRequestApproval()
    {
        var batch = new ServiceSetupBatch((_, _) => throw new AssertionException("Unexpected approval."));
        var host = new ServiceUninstallHost
        {
            IsPresent = _ => false, HistoryExists = () => false,
            RunBatch = action => ServiceSetupBatch.RunAsync(action, batch)
        };
        Assert.That(await ServiceUninstallController.RunAsync(true, host: host), Is.Zero);
    }

    [Test]
    public async Task DeclinedApprovalReportsRemainingServicesWithoutRequestingItAgain()
    {
        var approvals = 0;
        var batch = new ServiceSetupBatch((_, _) =>
        {
            approvals++;
            return Task.FromException(new Win32Exception(1223));
        });
        var host = new ServiceUninstallHost
        {
            IsPresent = _ => true,
            RunBatch = action => ServiceSetupBatch.RunAsync(action, batch),
            Remove = async (service, _, token) => { using var process = await Launch(service, token); }
        };
        Assert.That(await ServiceUninstallController.RunAsync(false, host: host), Is.EqualTo(7));
        Assert.That(approvals, Is.EqualTo(1));
    }

    [Test]
    public async Task PartialFailureContinuesCleanupAndReportsOnlyFailedComponents()
    {
        var calls = new List<string>();
        var host = new ServiceUninstallHost
        {
            IsPresent = service => service == "network" ? throw new IOException("cannot inspect") : true,
            RunBatch = action => action(),
            Remove = (service, _, _) =>
            {
                calls.Add(service);
                return service == "collection" ? Task.FromException(new IOException("history locked")) : Task.CompletedTask;
            }
        };
        Assert.That(await ServiceUninstallController.RunAsync(true, host: host), Is.EqualTo(5));
        Assert.That(calls, Is.EqualTo(new[] { "sensor", "collection" }));
    }

    private static Task<SetupHelperProcess> Launch(string service, CancellationToken token)
    {
        var (endpoint, _) = ServiceSetupBatchWire.Describe(service);
        return ServiceSetupBatch.StartAsync(new ProcessStartInfo(endpoint.SetupExecutableName)
        {
            WorkingDirectory = Path.GetTempPath()
        }, service, endpoint.SetupPipePrefix + Guid.NewGuid().ToString("N"), new string('a', 64), "Setup failed.", token);
    }
}
