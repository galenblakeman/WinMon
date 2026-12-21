using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

[TestFixture]
public sealed class SetupEntryPointTests
{
    [Test]
    public async Task InvalidArguments_ReturnFailureWithoutThrowing()
    {
        Assert.That(await Program.Main([]), Is.EqualTo(1));
    }

    [Test]
    [Category("Integration")]
    public async Task UninstalledProcess_CannotRunPrivilegedOperations()
    {
        Assert.That(await Program.Main(["--uninstall"]), Is.EqualTo(1));
        Assert.That(await Program.Main(["--revoke-user", "S-1-5-21-1-2-3-1001"]), Is.EqualTo(1));
        var pipe = Path.GetFileNameWithoutExtension(SetupPaths.SetupExecutableName) + "." + new string('a', 32);
        Assert.That(await Program.Main([
            "--pipe", pipe,
            "--token", new string('a', 64)
        ]), Is.EqualTo(1));
    }
}
