using NUnit.Framework;
using WinMon.Resources;

namespace WinMon.Mcp.Tests;

[TestFixture]
public sealed class LocalMcpApprovalTests
{
    [TestCase(6, true)] // IDYES
    [TestCase(7, false)] // IDNO
    [TestCase(2, false)] // IDCANCEL
    [TestCase(0, false)] // the dialog could not be shown
    public void OnlyAnExplicitYesApprovesTheNamedOperation(int answer, bool approved)
    {
        var shown = new List<(string Message, string Title)>();
        var result = LocalMcpApproval.Ask("read fixture paths", (message, title) =>
        {
            shown.Add((message, title));
            return answer;
        });

        Assert.That(result, Is.EqualTo(approved));
        Assert.That(shown.Single().Title, Is.EqualTo(Strings.McpSensitiveApprovalTitle));
        Assert.That(shown.Single().Message, Does.Contain("read fixture paths"));
    }

    [Test]
    public void AMissingDesktopLibraryRefusesTheOperation()
    {
        Assert.That(LocalMcpApproval.Ask("fixture", (_, _) => throw new DllNotFoundException()), Is.False);
        Assert.That(LocalMcpApproval.Ask("fixture", (_, _) => throw new EntryPointNotFoundException()), Is.False);
    }
}
