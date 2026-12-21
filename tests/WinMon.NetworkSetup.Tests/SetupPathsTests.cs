using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

public sealed class SetupPathsTests
{
    [Test]
    public void NetworkSetupDerivesItsExactIdentityFromTheNetworkEndpoint()
    {
        var install = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinMon",
            "NetworkMonitor");
        Assert.Multiple(() =>
        {
            Assert.That(SetupPaths.ServiceName, Is.EqualTo("WinMonNetworkMonitor"));
            Assert.That(SetupPaths.ServiceExecutableName, Is.EqualTo("WinMon.NetworkService.exe"));
            Assert.That(SetupPaths.SetupExecutableName, Is.EqualTo("WinMon.NetworkSetup.exe"));
            Assert.That(SetupPaths.InstallDirectory, Is.EqualTo(install));
            Assert.That(SetupPaths.ServiceExecutable, Is.EqualTo(Path.Combine(install, "WinMon.NetworkService.exe")));
            Assert.That(SetupPaths.InstalledSetupExecutable, Is.EqualTo(Path.Combine(install, "WinMon.NetworkSetup.exe")));
            Assert.That(SetupPaths.Endpoint.SetupPipePrefix, Is.EqualTo("WinMon.NetworkSetup."));
            Assert.That(SetupPaths.UninstallKey,
                Is.EqualTo(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinMonNetworkMonitor"));
            Assert.That(SetupPaths.SiblingPrefix, Is.EqualTo(".NetworkMonitor-"));
            Assert.That(InstalledFiles.Owner, Is.EqualTo("WinMonNetworkMonitor.v1"));
            Assert.That(SetupPaths.Package.ArchiveFileName, Is.EqualTo("network-service.zip"));
        });
    }
}
