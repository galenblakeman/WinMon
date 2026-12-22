using System.Windows.Controls;
using System.Windows.Documents;
using NUnit.Framework;
using WinMon.Controls;

namespace WinMon.Tests;

[Apartment(ApartmentState.STA)]
public sealed class AiReplyTextTests
{
    [Test]
    public void FormatsListsAndCodeWhileKeepingAddressesInert()
    {
        var block = new TextBlock();
        AiReplyText.Render(block, """
            ## Readings
            1. **CPU** and _memory_
            - [details](https://example.test/readings) \* `samples`
            ~~~text
            ```literal
            ~~~
            """);

        // The reply is built apart and added as one span; see AiReplyText.Render.
        var inlines = ((Span)block.Inlines.Single()).Inlines.ToArray();
        var runs = inlines.OfType<Run>().ToArray();
        Assert.That(inlines[0], Is.TypeOf<Bold>());
        Assert.That(inlines.OfType<Italic>().Single().Inlines.OfType<Run>().Single().Text, Is.EqualTo("memory"));
        Assert.That(inlines.OfType<Hyperlink>(), Is.Empty);
        Assert.That(runs.Select(run => run.Text), Does.Contain("1.  ").And.Contain("•  ")
            .And.Contain("details (https://example.test/readings)").And.Contain("*"));
        Assert.That(runs.Single(run => run.Text == "samples").FontFamily.Source, Is.EqualTo("Consolas"));
        Assert.That(runs.Single(run => run.Text == "```literal").FontFamily.Source, Is.EqualTo("Consolas"));
    }

    [Test]
    public void StreamingKeepsFinishedLinesAndMatchesTheFinishedReply()
    {
        const string reply = "## Readings\n\n- **CPU** is _high_\r\n~~~text\n# literal\n~~~\nDone";
        var pending = new AiStreamingReply();
        for (var length = 1; length <= reply.Length; length++) pending.Show(reply[..length]);

        var lines = pending.Children.Cast<TextBlock>().ToArray();
        Assert.That(lines.Select(Text), Is.EqualTo(new[] { "Readings", "", "•  CPU is high", "# literal", "Done" }));
        Assert.That(((Run)lines[3].Inlines.Single()).FontFamily.Source, Is.EqualTo("Consolas"));

        pending.Show(reply + " now");
        Assert.That(pending.Children.Cast<TextBlock>().Take(4), Is.EqualTo(lines.Take(4)), "finished lines are kept");
        Assert.That(Text((TextBlock)pending.Children[4]), Is.EqualTo("Done now"));

        // A chart marker can be taken back out of text that was already shown.
        pending.Show("Other");
        Assert.That(pending.Children.Cast<TextBlock>().Select(Text), Is.EqualTo(new[] { "Other" }));
        pending.Show("");
        Assert.That(pending.Children, Is.Empty);

        static string Text(TextBlock block) => new TextRange(block.ContentStart, block.ContentEnd).Text;
    }
}
