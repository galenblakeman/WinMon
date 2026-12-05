using NUnit.Framework;
using WinMon.Monitoring;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    [Category("Integration")]
    public void ReturningFromStartupSettingsDuringInventoryReadRefreshesAgain()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var reads = 0;
        ui.Window.StartupInventoryReaderForFixture = () =>
        {
            var read = Interlocked.Increment(ref reads);
            if (read == 1)
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("The first startup inventory read was not released.");
            }
            return new StartupInventoryResult(
                [new StartupEntry("Example", StartupSource.UserRun, "example.exe", "Run",
                    State: read == 1 ? StartupState.Enabled : StartupState.Disabled)], true);
        };

        var first = ui.Window.RefreshStartupAppsForFixtureAsync();
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            ui.Window.ReturnFromStartupSettingsForFixture();
            release.Set();
            FinishWindowCheck(first);
            Assert.Multiple(() =>
            {
                Assert.That(reads, Is.EqualTo(2));
                Assert.That(ui.Window.StartupAppsView.StartupEnabledValue.Text, Is.EqualTo("0"));
                Assert.That(ui.Window.StartupAppsView.StartupDisabledValue.Text, Is.EqualTo("1"));
            });
        }
        finally
        {
            release.Set();
        }
    }

    [Test]
    public void PartialStartupInventoryMarksTheVisibleCounts()
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        ui.Window.StartupAppsView.Update([], false);
        Assert.Multiple(() =>
        {
            Assert.That(ui.Window.StartupAppsView.StartupPartialValue.Text,
                Does.StartWith(Strings.StartupPartialLabel));
            Assert.That(ui.Window.StartupAppsView.StartupCounts.ToolTip,
                Is.EqualTo(Strings.StartupInventoryPartial));
        });

        ui.Window.StartupAppsView.Update([], true);
        Assert.Multiple(() =>
        {
            Assert.That(ui.Window.StartupAppsView.StartupPartialValue.Text, Is.Empty);
            Assert.That(ui.Window.StartupAppsView.StartupCounts.ToolTip, Is.Null);
        });
    }
}
