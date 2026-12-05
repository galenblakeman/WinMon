using Microsoft.Win32;
using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

public sealed class StartupInventoryCoverageTests
{
    [Test]
    public void ReadRunKeepsStringCommandsAndSkipsOtherValues()
    {
        var path = $@"Software\WinMon.Tests-StartupInventory-{Guid.NewGuid():N}";
        using var key = Registry.CurrentUser.CreateSubKey(path);
        Assert.That(key, Is.Not.Null);
        try
        {
            key.SetValue("launch", "app.exe --ready");
            key.SetValue("blank", "  ");
            key.SetValue("number", 7, RegistryValueKind.DWord);

            var entries = new List<StartupEntry>();
            Assert.That(StartupInventory.ReadRun(Registry.CurrentUser, StartupSource.UserRun, entries, path), Is.True);
            Assert.That(entries, Is.EqualTo(new[]
            {
                new StartupEntry("launch", StartupSource.UserRun, "app.exe --ready", $@"{Registry.CurrentUser.Name}\{path}")
            }));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }

    [Test]
    public void ReadRunTreatsMissingKeyAsComplete()
    {
        var entries = new List<StartupEntry>();
        var path = $@"Software\WinMon.Tests-Missing-{Guid.NewGuid():N}";
        Assert.That(StartupInventory.ReadRun(Registry.CurrentUser, StartupSource.UserRun, entries, path), Is.True);
        Assert.That(entries, Is.Empty);
    }
}
