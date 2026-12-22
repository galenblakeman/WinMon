using System.Text;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class StartupSourceTests
{
    private const string Namespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    [TestCase("<LogonTrigger/>", true, WindowsStartupState.Enabled)]
    [TestCase("<BootTrigger><Enabled>true</Enabled></BootTrigger>", true, WindowsStartupState.Enabled)]
    [TestCase("<LogonTrigger><Enabled>false</Enabled></LogonTrigger><TimeTrigger/>", true, WindowsStartupState.Disabled)]
    [TestCase("<LogonTrigger><Enabled>false</Enabled></LogonTrigger><BootTrigger/>", true, WindowsStartupState.Enabled)]
    [TestCase("<LogonTrigger/>", false, WindowsStartupState.Disabled)]
    public void TaskStateNeedsAnEnabledTaskAndStartupTrigger(string triggers, bool enabled, WindowsStartupState expected)
    {
        Assert.That(WindowsStartupTasks.Parse(@"\Sync", "Sync", enabled, Task(triggers))?.State, Is.EqualTo(expected));
    }

    [Test]
    public void OtherTriggersAreNotStartupTasks()
    {
        Assert.That(WindowsStartupTasks.Parse(@"\Daily", "Daily", true, Task("<CalendarTrigger/><IdleTrigger/>")), Is.Null);
        Assert.That(WindowsStartupTasks.Parse(@"\None", "None", true, $"<Task xmlns=\"{Namespace}\"/>"), Is.Null);
    }

    [TestCase(@"\Microsoft\Windows\Shell\Item", WindowsStartupSource.WindowsTask)]
    [TestCase(@"\Microsoft\Office\Item", WindowsStartupSource.ScheduledTask)]
    [TestCase(@"\Microsoft\WindowsExtra\Item", WindowsStartupSource.ScheduledTask)]
    public void TaskKeepsItsSourceCommandAndLocation(string path, WindowsStartupSource source)
    {
        Assert.That(WindowsStartupTasks.Parse(path, "Item", true, Task("<LogonTrigger/>")), Is.EqualTo(
            new WindowsStartupRegistration("Item", source, "\"C:\\Program Files\\Sync\\sync.exe\" --quiet", path,
                WindowsStartupState.Enabled)));
    }

    [Test]
    public void PackageStartupTasksUseTheirStoredStateAndAPlainName()
    {
        const string manifest = """
            <Package xmlns:d="desktop" xmlns:u="uap5"><Applications>
              <Application Id="App" Executable="app\main.exe"><Extensions>
                <d:Extension Category="windows.startupTask" Executable="app\start.exe"><d:StartupTask TaskId="One" DisplayName="Example Chat"/></d:Extension>
                <u:Extension Category="windows.startupTask"><u:StartupTask TaskId="Two" DisplayName="ms-resource:Name"/></u:Extension>
                <u:Extension Category="windows.protocol"/>
              </Extensions></Application></Applications></Package>
            """;
        const string fullName = "Example.Chat_1.2.0.0_x64__abc123";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(manifest));

        var entries = WindowsPackagedStartup.Parse(stream, fullName, @"C:\Apps\Chat", "@{Example.Chat?ms-resource:x}",
            (family, task) => (family, task) == ("Example.Chat_abc123", "One") ? 2 : null).ToArray();

        Assert.That(entries, Is.EqualTo(new[]
        {
            new WindowsStartupRegistration("Example Chat", WindowsStartupSource.PackagedApp,
                "\"C:\\Apps\\Chat\\app\\start.exe\"", fullName + @"\One", WindowsStartupState.Enabled),
            new WindowsStartupRegistration("Example.Chat", WindowsStartupSource.PackagedApp,
                "\"C:\\Apps\\Chat\\app\\main.exe\"", fullName + @"\Two", WindowsStartupState.Unknown)
        }));
    }

    [TestCase(0, WindowsStartupState.Disabled)]
    [TestCase(1, WindowsStartupState.Disabled)]
    [TestCase(2, WindowsStartupState.Enabled)]
    [TestCase(3, WindowsStartupState.Disabled)]
    [TestCase(4, WindowsStartupState.Enabled)]
    [TestCase(9, WindowsStartupState.Unknown)]
    public void PackageStatesMatchWindows(int value, WindowsStartupState expected)
    {
        Assert.That(WindowsPackagedStartup.DecodeState(value), Is.EqualTo(expected));
    }

    [Test]
    [NUnit.Framework.Category("Integration")]
    public void EverySourceIsReadableForAStandardUser()
    {
        var inventory = WindowsStartupInventory.Read();
        TestContext.Out.WriteLine(string.Join(", ", inventory.Entries.GroupBy(entry => (entry.Source, entry.State))
            .Select(group => $"{group.Key}={group.Count()}")));
        Assert.That(inventory.Unreadable, Is.Empty);
        Assert.That(inventory.Complete, Is.True);
        // Windows always registers sign-in tasks for itself.
        Assert.That(inventory.Entries.Any(entry => entry.Source == WindowsStartupSource.WindowsTask), Is.True);
    }

    private static string Task(string triggers) =>
        $"<Task xmlns=\"{Namespace}\"><Triggers>{triggers}</Triggers><Actions><Exec>" +
        @"<Command>C:\Program Files\Sync\sync.exe</Command><Arguments>--quiet</Arguments></Exec></Actions></Task>";
}
