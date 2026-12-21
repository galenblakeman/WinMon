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
}
