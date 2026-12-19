using System.Diagnostics;
using Microsoft.Win32;
using NUnit.Framework;
using WinMon.Monitoring;

namespace WinMon.Tests;

public sealed class StartupInventoryCoverageTests
{
    [TestCase(true)]
    [TestCase(false)]
    public void StartupMetadataReadsTheExecutableFromACommandWithArguments(bool quoted)
    {
        var directory = Directory.CreateTempSubdirectory("WinMon.StartupMetadata.");
        try
        {
            var source = typeof(StartupInventory).Assembly.Location;
            var executable = Path.Combine(directory.FullName, "Startup fixture.EXE");
            File.Copy(source, executable);
            var command = quoted ? $"\"{executable}\" --ready" : $"{executable} --ready";
            var entry = new StartupEntry("Startup fixture", StartupSource.UserRun, command, "Run");
            var info = FileVersionInfo.GetVersionInfo(source);
            var expectedName = string.IsNullOrWhiteSpace(info.FileDescription) ? info.ProductName : info.FileDescription;

            var result = StartupInventory.WithMetadata(entry);

            Assert.That(result.DisplayName, Is.Not.Empty);
            Assert.That(result.DisplayName, Is.EqualTo(expectedName?.Trim()));
            Assert.That(result.Publisher, Is.EqualTo(info.CompanyName?.Trim() ?? ""));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [TestCase("\"unfinished.exe")]
    [TestCase("script.cmd --ready")]
    [TestCase("\"script.cmd\" --ready")]
    public void StartupMetadataPreservesTheEntryWhenTheCommandHasNoExecutable(string command)
    {
        var entry = new StartupEntry("Startup fixture", StartupSource.UserRun, command, "Run");
        Assert.That(StartupInventory.WithMetadata(entry), Is.SameAs(entry));
    }

    [TestCase("desktop.ini")]
    [TestCase("DeSkToP.InI")]
    [Category("Integration")]
    public void ReadFolderSkipsDesktopIniAndKeepsOtherFiles(string desktopIniName)
    {
        var folder = Path.Combine(Path.GetTempPath(), "WinMon.StartupInventory", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, desktopIniName), "[.ShellClassInfo]");
            File.WriteAllText(Path.Combine(folder, "settings.ini"), "other entry");

            var entries = new List<StartupEntry>();
            Assert.That(StartupInventory.ReadFolder(folder, Registry.CurrentUser, StartupSource.UserFolder, entries),
                Is.True);
            Assert.That(entries.Select(entry => entry.Name), Is.EqualTo(new[] { "settings" }));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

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
                new StartupEntry("launch", StartupSource.UserRun, "app.exe --ready", $@"{Registry.CurrentUser.Name}\{path}",
                    State: StartupState.Enabled)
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

    [TestCase(0x02, nameof(StartupState.Enabled))]
    [TestCase(0x03, nameof(StartupState.Disabled))]
    [TestCase(0x06, nameof(StartupState.Unknown))]
    [TestCase(0x07, nameof(StartupState.Unknown))]
    public void DecodeApprovalStateRecognizesOnlyKnownValues(byte state, string expected)
    {
        Assert.That(StartupInventory.DecodeApprovalState([state, 0, 0, 0]),
            Is.EqualTo(Enum.Parse<StartupState>(expected)));
    }

    [Test]
    public void DecodeApprovalStateRejectsMissingOrMalformedData()
    {
        Assert.Multiple(() =>
        {
            Assert.That(StartupInventory.DecodeApprovalState(null), Is.EqualTo(StartupState.Unknown));
            Assert.That(StartupInventory.DecodeApprovalState([0x02]), Is.EqualTo(StartupState.Unknown));
            Assert.That(StartupInventory.DecodeApprovalState([0x02, 1, 0, 0]), Is.EqualTo(StartupState.Unknown));
        });
    }
}
