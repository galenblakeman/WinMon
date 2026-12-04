using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class ProcessRowFocusTests
{
    [OneTimeSetUp]
    public void LoadApplicationResources()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources["RangeChip"] = new Style(typeof(RadioButton));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RankingChange_UpdatesVisualAndTabOrderWhilePreservingFocus(bool focusHyperlink)
    {
        var view = new ProcessesView();
        var window = new Window { Content = view, Width = 1000, Height = 900 };
        var link = new Hyperlink(new Run("About"));
        var dialog = new Window { Content = new TextBlock(link), Width = 300, Height = 200 };

        void Update(bool reverse)
        {
            ProcessUsage[] processes =
            [
                new(20, 10, "first", 1, reverse ? 100UL : 200UL),
                new(30, 10, "second", 1, reverse ? 200UL : 100UL)
            ];
            var sample = new MonitorSample(DateTimeOffset.Now, 10, processes, 0);
            view.Update(new([sample], sample, sample, null, sample, sample, false, null, true,
                new(10, ProcessSort.Memory, false, false, false)));
        }

        try
        {
            Update(false);
            window.Show();
            window.Activate();
            window.UpdateLayout();
            var rows = (RankedProcessRowsPanel)view.FindName("ProcessRows");
            var first = rows.Children.OfType<ProcessRow>().First();
            var second = rows.Children.OfType<ProcessRow>().Skip(1).First();
            IInputElement target = Pin(first);
            if (focusHyperlink)
            {
                dialog.Owner = window;
                dialog.Show();
                dialog.Activate();
                target = link;
            }

            Assert.That(Keyboard.Focus(target), Is.SameAs(target), "The regression requires actual keyboard focus");

            Assert.DoesNotThrow(() => Update(true));
            window.UpdateLayout();

            Assert.Multiple(() =>
            {
                Assert.That(rows.Children.OfType<ProcessRow>().First(), Is.SameAs(first));
                Assert.That(VisualTreeHelper.GetChild(rows, 2), Is.SameAs(second));
                Assert.That(VisualTreeHelper.GetChild(rows, 3), Is.SameAs(first));
                Assert.That(second.TranslatePoint(new Point(), rows).Y,
                    Is.LessThan(first.TranslatePoint(new Point(), rows).Y));
                Assert.That(Keyboard.FocusedElement, Is.SameAs(target));
            });

            if (!focusHyperlink)
            {
                var topPin = Pin(second);
                Assert.That(Keyboard.Focus(topPin), Is.SameAs(topPin));
                Assert.That(topPin.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)), Is.True);
                Assert.That(first.IsKeyboardFocusWithin, Is.True, "Tab should reach the next row in rank order");
            }
        }
        finally
        {
            dialog.Close();
            window.Close();
        }
    }

    private static Button Pin(ProcessRow row)
    {
        return row.Children.OfType<Panel>().SelectMany(panel => panel.Children.OfType<Button>()).Single();
    }
}