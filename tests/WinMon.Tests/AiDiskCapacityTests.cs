using System.Net.Http;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

public sealed class AiDiskCapacityTests
{
    [TestCase("Are any of my disks getting full?", true)]
    [TestCase("Is my drive running out of space?", true)]
    [TestCase("How much free disk space do I have?", true)]
    [TestCase("Do I need more disk space?", true)]
    [TestCase("Is my disk slow?", false)]
    [TestCase("How do I free up disk space?", false)]
    public void RecognizesCurrentDiskCapacityQuestions(string question, bool expected) =>
        Assert.That(AiDiskCapacity.Matches(question), Is.EqualTo(expected));

    [Test]
    [Category("Integration")]
    public void ReadsConsistentCapacityForTheWindowsVolume()
    {
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
        var volume = AiDiskCapacity.Read(CancellationToken.None)
            .Single(candidate => string.Equals(candidate.Root, systemRoot, StringComparison.OrdinalIgnoreCase));

        Assert.That(volume.TotalBytes, Is.Positive);
        Assert.That(volume.FreeBytes, Is.InRange(0L, volume.TotalBytes!.Value));
    }

    [Test]
    public void FlagsTheThresholdAndKeepsUnreadableDrivesExplicit()
    {
        var now = DateTimeOffset.UtcNow;
        var reply = AiDiskCapacity.Format(
            [new("C:", 100L << 30, 10L << 30), new("D:", 100L << 30, 20L << 30), new("E:", null, null)], now);
        var threshold = Strings.Format(Strings.PercentInteger, 90);
        Assert.That(reply, Does.Contain(Strings.Format(Strings.AiDiskCapacityRow, "C:",
                UsageText.Bytes(10L << 30), UsageText.Bytes(100L << 30), Strings.Format(Strings.PercentOneDecimal, 90)))
            .And.Contain(Strings.Format(Strings.AiDiskCapacityNearFull, threshold))
            .And.Contain($"E: · {Strings.Unavailable}")
            .And.Not.Contain(Strings.Format(Strings.AiDiskCapacityBelowThreshold, threshold)));
        Assert.That(AiDiskCapacity.Format([new("C:", 100, 20)], now),
            Does.Contain(Strings.Format(Strings.AiDiskCapacityBelowThreshold, threshold)));
    }
}

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [TestCase(true)]
    [TestCase(false)]
    public void AskAiDiskCapacityUsesOnlyLocalReadingsAndHonorsDataPermission(bool allow)
    {
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        var panel = OpenApprovalPanel(window);
        window.Preferences = window.Preferences.WithAiDataMode(allow ? AiDataMode.Review : AiDataMode.Off);
        using var handler = new UsageReplyHandler();
        using var http = new HttpClient(handler);

        FinishWindowCheck(window.AskAiAsync("Do I need more disk space?", new AiClient(http, http),
            _ => throw new InvalidOperationException("The local lookup tried to read a provider key."),
            readDiskCapacity: _ => allow
                ? [new("C:", 100L << 30, 5L << 30)]
                : throw new InvalidOperationException("The local lookup read data with access off.")));

        Assert.That(handler.Payloads, Is.Empty);
        if (!allow)
        {
            Assert.That(panel.Status.Text, Is.EqualTo(Strings.AiDiskCapacityNeedsData));
            return;
        }
        var reply = ((AiChatLine[])panel.Transcript.ItemsSource)[^1];
        Assert.That(reply.Text, Does.Contain("C:").And.Contain(UsageText.Bytes(5L << 30))
            .And.Contain(Strings.Format(Strings.PercentOneDecimal, 95)));
        Assert.That(reply.WinMonData, Is.EqualTo(reply.Text));
    }
}
