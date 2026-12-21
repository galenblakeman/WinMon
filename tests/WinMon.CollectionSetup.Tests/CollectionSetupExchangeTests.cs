using NUnit.Framework;
using WinMon.NetworkSetup;

namespace WinMon.CollectionSetup.Tests;

// The shared request exchange is tested in WinMon.NetworkSetup.Tests (SetupExchangeTests).
public sealed class CollectionSetupExchangeTests
{
    [Test]
    public void PackageLoadingRejectsTheTestHostBeforeReadingAServiceBundle()
    {
        Assert.That(() => Program.OpenOwnPackage(), Throws.TypeOf<UnauthorizedAccessException>()
            .With.Message.EqualTo("Untrusted setup executable name."));
    }
}
