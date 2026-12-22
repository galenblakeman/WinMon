using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void DesktopContextDistinguishesTheCapturedSelectionFromSearchMatches()
    {
        var captured = new AiDesktopContext("processes", "process", "vmmem", 22096, 1234,
            ProcessLifetimeDomain.WindowsFileTime, "vmmem", false, false, 10, "Cpu", false, false,
            null, "C:", "D:", "Ethernet");
        var text = captured.Format();

        Assert.That(text, Does.Contain("selection kind=process · name=vmmem · pid=22096 · startToken=1234")
            .And.Contain("processView search=vmmem")
            .And.Contain("primaryDisk=C: · secondaryDisk=D: · networkAdapter=Ethernet")
            .And.Not.Contain("42216"));
    }

    [TestCase("Which process is selected in the WinMon UI right now?", true)]
    [TestCase("Which rows match vmmem?", false)]
    public void SelectionQuestionsRouteToDesktopContext(string question, bool expected) =>
        Assert.That(AiDesktopContext.Matches(question), Is.EqualTo(expected));
}
