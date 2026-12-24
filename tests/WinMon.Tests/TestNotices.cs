using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WinMon.Controls;

namespace WinMon.Tests;

/// <summary>Runs an action that may show modal notices, closing each one and returning its title and text.</summary>
internal static class TestNotices
{
    internal static (string Title, string Text)[] Capture(Action action)
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var added = new List<string>();
        foreach (var (key, value) in new (string, object)[]
                 {
                     ("CaptionButton", new Style(typeof(Button))), ("Surface", Brushes.White), ("Text", Brushes.Black)
                 })
            if (!app.Resources.Contains(key))
            {
                app.Resources[key] = value;
                added.Add(key);
            }

        var notices = new List<(string, string)>();
        var timer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            foreach (var dialog in app.Windows.OfType<MessageDialog>().Where(dialog => dialog.IsVisible).ToArray())
            {
                notices.Add((dialog.Title, string.Join("\n",
                    TestTree.Logical<TextBlock>((DependencyObject)dialog.Content).Select(text => text.Text))));
                dialog.Close();
            }
        };
        timer.Start();
        try
        {
            action();
        }
        finally
        {
            timer.Stop();
            foreach (var key in added) app.Resources.Remove(key);
        }

        return [.. notices];
    }
}
