using System.ComponentModel;
using System.Runtime.InteropServices;
using NUnit.Framework;
using WinMon.NetworkSetup;

namespace WinMon.CollectionSetup.Tests;

public sealed class CollectionServiceConfigurationTests
{
    [Test]
    public void CollectionSetupDerivesItsExactIdentityFromTheCollectionEndpoint()
    {
        var install = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinMon",
            "Collection");
        Assert.Multiple(() =>
        {
            Assert.That(SetupPaths.ServiceName, Is.EqualTo("WinMonCollection"));
            Assert.That(SetupPaths.ServiceExecutableName, Is.EqualTo("WinMon.CollectionService.exe"));
            Assert.That(SetupPaths.SetupExecutableName, Is.EqualTo("WinMon.CollectionSetup.exe"));
            Assert.That(SetupPaths.InstallDirectory, Is.EqualTo(install));
            Assert.That(SetupPaths.ServiceExecutable, Is.EqualTo(Path.Combine(install, "WinMon.CollectionService.exe")));
            Assert.That(SetupPaths.InstalledSetupExecutable,
                Is.EqualTo(Path.Combine(install, "WinMon.CollectionSetup.exe")));
            Assert.That(SetupPaths.Endpoint.SetupPipePrefix, Is.EqualTo("WinMon.CollectionSetup."));
            Assert.That(SetupPaths.UninstallKey,
                Is.EqualTo(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinMonCollection"));
            Assert.That(SetupPaths.SiblingPrefix, Is.EqualTo(".Collection-"));
            Assert.That(InstalledFiles.Owner, Is.EqualTo("WinMonCollection.v1"));
            Assert.That(SetupPaths.Package.ArchiveFileName, Is.EqualTo("collection-service.zip"));
        });
    }

    [TestCase(2u, false)]
    [TestCase(3u, true)]
    [TestCase(4u, false)]
    public void ReadsTheOwnedStartTypeFromTheTwoPassQuery(uint startType, bool emptyDependencies)
    {
        using var data = new Configuration(startType, dependencies: emptyDependencies ? "" : null);
        Assert.That(NativeService.ReadCheckedConfiguration(data.Query), Is.EqualTo(startType));
        Assert.That(data.Calls, Is.EqualTo(2));
    }

    [TestCase(1u, null, null, null)]
    [TestCase(2u, "LocalSystem", null, null)]
    [TestCase(2u, null, "other.exe", null)]
    [TestCase(2u, null, null, "EventLog")]
    public void RejectsConfigurationThatDoesNotBelongToTheCollector(uint startType, string? account,
        string? path, string? dependencies)
    {
        using var data = new Configuration(startType, account, path, dependencies);
        Assert.That(() => NativeService.ReadCheckedConfiguration(data.Query),
            Throws.TypeOf<UnauthorizedAccessException>().With.Message.EqualTo(
                "Service name belongs to a different configuration."));
    }

    [TestCase(0u)]
    [TestCase(8193u)]
    public void RejectsUnusableSizeWithoutRequestingTheBody(uint size)
    {
        var calls = 0;
        bool Query(IntPtr buffer, uint length, out uint needed)
        {
            calls++;
            Assert.That(buffer, Is.EqualTo(IntPtr.Zero));
            Assert.That(length, Is.Zero);
            needed = size;
            return false;
        }
        Assert.That(() => NativeService.ReadCheckedConfiguration(Query),
            Throws.TypeOf<InvalidDataException>().With.Message.EqualTo("Invalid service configuration size."));
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void SecondQueryFailureRetainsTheNativeError()
    {
        bool Query(IntPtr buffer, uint length, out uint needed)
        {
            needed = 256;
            if (buffer != IntPtr.Zero) Marshal.SetLastPInvokeError(5);
            return false;
        }
        var error = Assert.Throws<Win32Exception>(() => NativeService.ReadCheckedConfiguration(Query));
        Assert.That(error!.NativeErrorCode, Is.EqualTo(5));
    }

    [Test]
    public void InvalidNativeHandleKeepsTheSizeErrorAndRemainsOwnedByItsCaller()
    {
        using var handle = new SafeScHandle();
        Assert.That(() => NativeService.ReadExactConfiguration(handle), Throws.TypeOf<InvalidDataException>());
        Assert.That(handle.IsClosed, Is.False);
    }

    private sealed class Configuration(uint startType, string? account = null, string? path = null,
        string? dependencies = null) : IDisposable
    {
        private readonly IntPtr _account = Marshal.StringToHGlobalUni(account ?? @"NT SERVICE\WinMonCollection");
        private readonly IntPtr _path = Marshal.StringToHGlobalUni(path ?? $"\"{SetupPaths.ServiceExecutable}\"");
        private readonly IntPtr _dependencies = Marshal.StringToHGlobalUni(dependencies);
        internal int Calls { get; private set; }

        internal bool Query(IntPtr buffer, uint size, out uint needed)
        {
            Calls++;
            needed = (uint)Marshal.SizeOf<QueryServiceConfigData>();
            if (buffer == IntPtr.Zero)
            {
                Assert.That(size, Is.Zero);
                return false;
            }
            Assert.That(size, Is.EqualTo(needed));
            Marshal.StructureToPtr(new QueryServiceConfigData
            {
                ServiceType = 0x10, StartType = startType, ServiceStartName = _account,
                BinaryPathName = _path, Dependencies = _dependencies
            }, buffer, false);
            return true;
        }

        public void Dispose()
        {
            Marshal.FreeHGlobal(_dependencies);
            Marshal.FreeHGlobal(_path);
            Marshal.FreeHGlobal(_account);
        }
    }
}
