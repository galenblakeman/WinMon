using System.Drawing;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NUnit.Framework;
using WinMon.Preferences;
using WinMon.Resources;
using Color = System.Drawing.Color;
using Forms = System.Windows.Forms;
using Size = System.Windows.Size;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
[SetCulture("en-US")]
[SetUICulture("en-US")]
public sealed class CustomPaletteLibraryTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Test]
    public void CopyMenuAppliesSavedColorsAndUndoRestoresThePreviousColors()
    {
        var editor = new CustomPaletteEditor();
        var original = editor.Palette;
        var saved = new NamedChartPalette(Guid.NewGuid(), "Fixture copy", original with { Cpu = "#134679" });
        editor.CopySources = [saved];
        ContextMenu? menu = null;
        editor.ShowCopyMenu = value => menu = value;
        editor.CopyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(menu, Is.Not.Null);
        Assert.That(menu!.Items.OfType<Separator>().Count(), Is.EqualTo(1));
        var item = menu.Items.OfType<MenuItem>().Single(item => (item.Header as TextBlock)?.Text == saved.Name);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(editor.Palette, Is.EqualTo(saved.Colors));
        Assert.That(editor.UndoButton.Visibility, Is.EqualTo(Visibility.Visible));
        editor.UndoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(editor.Palette, Is.EqualTo(original));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void SwatchUsesTheCurrentColorAndAppliesOnlyAnAcceptedChange(bool accept)
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var editor = new CustomPaletteEditor();
        var window = new Window
            { Content = editor, Width = 550, Height = 500, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            editor.UpdateLayout();
            var field = editor.ColorField(0);
            Assert.That(field, Is.Not.Null);
            var label = field!.Text;
            var original = editor.Palette;
            var calls = 0;
            editor.ShowColorPicker = (dialog, _) =>
            {
                calls++;
                Assert.That(dialog.Color.ToArgb(), Is.EqualTo(ColorTranslator.FromHtml(label).ToArgb()));
                dialog.Color = Color.FromArgb(13, 27, 42);
                return accept ? Forms.DialogResult.OK : Forms.DialogResult.Cancel;
            };
            var click = typeof(CustomPaletteEditor).GetMethod("Swatch_Click", PrivateInstance)!
                .CreateDelegate<Action<object, RoutedEventArgs>>(editor);
            click(new Button { DataContext = field.DataContext }, new RoutedEventArgs(Button.ClickEvent));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(editor.Palette, Is.EqualTo(accept ? original with { Cpu = "#0D1B2A" } : original));
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void DeletingAnActivePaletteChangesTheDraftOnlyAfterConfirmation(bool accept)
    {
        var saved = new NamedChartPalette(Guid.NewGuid(), "Fixture deletion", ChartPalettes.Copy("Classic", false));
        var window =
            new SettingsWindow(new MonitorPreferences { ChartPalette = saved.Selection, CustomPalettes = [saved] },
                () => []);
        try
        {
            var confirmations = new List<(string Message, string Title)>();
            window.ConfirmPaletteChange = (message, title) =>
            {
                confirmations.Add((message, title));
                return accept;
            };
            var delete = typeof(SettingsWindow).GetMethod("DeletePalette", PrivateInstance)!
                .CreateDelegate<Action<NamedChartPalette>>(window);
            delete(saved);
            Assert.That(confirmations,
                Is.EqualTo(new[]
                    { (Strings.Format(Strings.PaletteDeleteActive, saved.Name), Strings.PaletteDeleteTitle) }));
            Assert.That(window.PaletteLibrary.Entries.Select(row => row.Entry),
                Is.EqualTo(accept ? Array.Empty<NamedChartPalette>() : new[] { saved }));
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void ImportChangesTheDraftOnlyWhenBothDialogsAccept(bool selectFile, bool confirm)
    {
        var folder = Directory.CreateTempSubdirectory();
        var path = Path.Combine(folder.FullName, "owned" + ChartPaletteFile.Extension);
        var palette = new NamedChartPalette(Guid.NewGuid(), "Fixture import", ChartPalettes.Copy("Classic", false));
        var window = new SettingsWindow(new MonitorPreferences(), () => []);
        try
        {
            ChartPaletteFile.Write(path, [palette]);
            window.ShowPaletteImportPicker = dialog =>
            {
                dialog.FileName = path;
                return selectFile;
            };
            var confirmations = new List<string>();
            window.ConfirmPaletteChange = (message, _) =>
            {
                confirmations.Add(message);
                return confirm;
            };
            typeof(SettingsWindow).GetMethod("ImportPalettes", PrivateInstance)!.CreateDelegate<Action>(window)();
            Assert.That(confirmations.Count, Is.EqualTo(selectFile ? 1 : 0));
            if (selectFile) Assert.That(confirmations[0], Does.Contain(palette.Name));
            Assert.That(window.PaletteLibrary.Entries.Select(row => row.Entry.Name),
                Is.EqualTo(selectFile && confirm ? new[] { palette.Name } : Array.Empty<string>()));
        }
        finally
        {
            window.Close();
            File.Delete(path);
            folder.Delete();
        }
    }

    [Test]
    public void RowButtonsRequestThePaletteTheyWereBoundTo()
    {
        var (library, selected, other) = ArrangeLibrary();
        var edited = new List<NamedChartPalette>();
        var menus = new List<(NamedChartPalette Palette, Button Button)>();
        library.EditRequested += edited.Add;
        library.MenuRequested += (palette, button) => menus.Add((palette, button));
        var edit = RowButton(library, other, entry => entry.EditLabel);
        var more = RowButton(library, selected, entry => entry.MoreLabel);
        edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Multiple(() =>
        {
            Assert.That(edited, Is.EqualTo(new[] { other }));
            Assert.That(menus, Is.EqualTo(new[] { (selected, more) }));
            Assert.That(library.Entries.Single(item => item.Entry == selected).Status,
                Is.EqualTo(Strings.PaletteSelectedForCharts));
        });
    }

    [Test]
    public void FocusingAnExistingPaletteBringsItsEditButtonIntoView()
    {
        var (library, _, other) = ArrangeLibrary();
        var edit = RowButton(library, other, entry => entry.EditLabel);
        var requests = new List<object>();
        edit.RequestBringIntoView += (sender, _) => requests.Add(sender);
        library.FocusPalette(Guid.Empty);
        Assert.That(requests, Is.Empty);
        library.FocusPalette(other.Id);
        Assert.That(requests, Is.EqualTo(new[] { edit }));
    }

    private static (CustomPaletteLibrary Library, NamedChartPalette Selected, NamedChartPalette Other) ArrangeLibrary()
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var library = new CustomPaletteLibrary();
        var selected = new NamedChartPalette(Guid.NewGuid(), "Selected fixture", ChartPalettes.Copy("Classic", false));
        var other = new NamedChartPalette(Guid.NewGuid(), "Other fixture", ChartPalettes.Copy("Classic", false));
        library.Update([selected, other], "Classic", selected.Selection);
        library.Measure(new Size(700, 350));
        library.Arrange(new Rect(0, 0, 700, 350));
        library.UpdateLayout();
        return (library, selected, other);
    }

    private static Button RowButton(CustomPaletteLibrary library, NamedChartPalette palette,
        Func<CustomPaletteLibrary.Row, string> label)
    {
        var row = library.Entries.Single(item => item.Entry == palette);
        var container = (ContentPresenter)library.Rows.ItemContainerGenerator.ContainerFromItem(row);
        return VisualButtons(container).Single(button => AutomationProperties.GetName(button) == label(row));
    }

    private static IEnumerable<Button> VisualButtons(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is Button button) yield return button;
            foreach (var descendant in VisualButtons(child)) yield return descendant;
        }
    }
}