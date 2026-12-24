using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using WinMon.Controls;

namespace WinMon.Preferences;

public sealed partial class SettingsWindow
{
    private string SelectedChartPalette => _paletteSelector.SelectedValue as string ?? "Classic";

    private static string PaletteFileFilter =>
        $"{Strings.PaletteFileFilterLabel} (*{ChartPaletteFile.Extension})|*{ChartPaletteFile.Extension}";

    internal Func<OpenFileDialog, bool?>? ShowPaletteImportPicker { get; set; }
    internal Func<SaveFileDialog, bool?>? ShowPaletteExportPicker { get; set; }
    internal Func<string, string, bool>? ConfirmPaletteChange { get; set; }

    private bool ConfirmPalette(string message, string title)
    {
        return ConfirmPaletteChange is { } confirm
            ? confirm(message, title)
            : MessageDialog.Confirm(this, message, title, title);
    }

    private void RefreshPaletteLibrary(string selection)
    {
        _refreshingPaletteLibrary = true;
        try
        {
            while (_paletteChoices.Count > ChartPalettes.Names.Count)
                _paletteChoices.RemoveAt(_paletteChoices.Count - 1);
            foreach (var entry in OrderedPalettes())
                _paletteChoices.Add(new PaletteChoice(entry.Selection, entry));

            _paletteSelector.SelectedValue = selection;
        }
        finally
        {
            _refreshingPaletteLibrary = false;
        }

        UpdatePalettePreviews();
        UpdatePaletteRows();
    }

    private NamedChartPalette[] OrderedPalettes()
    {
        return _paletteDraft.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private void UpdatePaletteRows()
    {
        _paletteLibrary.Update(OrderedPalettes(), _appliedPalette, SelectedChartPalette);
    }

    internal ChartPaletteDialog CreatePaletteDialog(NamedChartPalette? source, bool duplicate = false)
    {
        var (light, finish) = PaletteAppearance();
        var original = duplicate ? null : source;
        var name = original?.Name ?? "";
        if (duplicate && source is not null)
        {
            var names = _paletteDraft.Select(entry => entry.Name).ToHashSet(NamedChartPalette.NameComparer);
            name = NamedChartPalette.UniqueName(source.Name, names);
        }

        var colors = source?.Colors ?? NamedChartPalette.Find(_paletteDraft, SelectedChartPalette)?.Colors ??
            ChartPalettes.Copy(SelectedChartPalette, light);
        return new ChartPaletteDialog(original is null ? Strings.PaletteNewTitle : Strings.PaletteEditTitle,
            original?.Id ?? Guid.NewGuid(), name, colors, _paletteDraft, light, finish) { Owner = this };
    }

    private void EditPalette(NamedChartPalette? source, bool duplicate)
    {
        var dialog = CreatePaletteDialog(source, duplicate);
        if (dialog.ShowDialog() == true && dialog.Result is { } result)
        {
            ApplyPaletteEdit(result);
            _paletteLibrary.FocusPalette(result.Id);
        }
    }

    internal void ApplyPaletteEdit(NamedChartPalette entry)
    {
        var index = _paletteDraft.FindIndex(palette => palette.Id == entry.Id);
        if (index < 0) _paletteDraft.Add(entry);
        else _paletteDraft[index] = entry;
        RefreshPaletteLibrary(SelectedChartPalette);
        UpdateAppearancePreview();
    }

    private void OpenPaletteMenu(NamedChartPalette entry, Button button)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        Add(Strings.PaletteUseForCharts, () =>
        {
            _paletteSelector.SelectedValue = entry.Selection;
            _paletteLibrary.FocusPalette(entry.Id);
        }, entry.Selection != SelectedChartPalette);
        Add(Strings.PaletteDuplicate, () => EditPalette(entry, true));
        Add(Strings.PaletteExportOne, () => ExportPalettes([entry], Strings.PaletteExportOne));
        menu.Items.Add(new Separator());
        Add(Strings.PaletteDelete, () => DeletePalette(entry));
        menu.IsOpen = true;

        void Add(string label, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    private void DeletePalette(NamedChartPalette entry)
    {
        var selected = SelectedChartPalette == entry.Selection;
        var message = Strings.Format(selected ? Strings.PaletteDeleteActive : Strings.PaletteDeleteConfirm, entry.Name);
        if (!ConfirmPalette(message, Strings.PaletteDeleteTitle)) return;

        var index = Array.IndexOf(OrderedPalettes(), entry);
        _paletteDraft.Remove(entry);
        RefreshPaletteLibrary(selected ? "Classic" : SelectedChartPalette);
        UpdateAppearancePreview();
        var rows = _paletteLibrary.Entries;
        _paletteLibrary.FocusPalette(rows.Count == 0
            ? Guid.Empty
            : rows[Math.Clamp(index, 0, rows.Count - 1)].Entry.Id);
    }

    private void ImportPalettes()
    {
        var picker = new OpenFileDialog
        {
            Title = Strings.PaletteImportTitle,
            Filter = PaletteFileFilter
        };
        if ((ShowPaletteImportPicker is { } show ? show(picker) : picker.ShowDialog(this)) != true) return;
        try
        {
            var imported = ChartPaletteFile.Read(picker.FileName, _paletteDraft);
            var names = string.Join(Environment.NewLine, imported.Select(entry => entry.Name));
            var message = Strings.Format(Strings.PaletteImportConfirm, imported.Length, names);
            if (!ConfirmPalette(message, Strings.PaletteImportTitle)) return;

            _paletteDraft.AddRange(imported);
            RefreshPaletteLibrary(SelectedChartPalette);
            UpdateAppearancePreview();
            _paletteLibrary.FocusPalette(imported[0].Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowPaletteFileError(picker.FileName, Strings.PaletteImportTitle, ex);
        }
    }

    private void ExportPalettes(IReadOnlyList<NamedChartPalette> palettes, string title)
    {
        if (palettes.Count == 0) return;
        var picker = new SaveFileDialog
        {
            Title = title,
            Filter = PaletteFileFilter,
            DefaultExt = ChartPaletteFile.Extension,
            FileName = "WinMon" + ChartPaletteFile.Extension,
            OverwritePrompt = true
        };
        if ((ShowPaletteExportPicker is { } show ? show(picker) : picker.ShowDialog(this)) != true) return;
        try
        {
            ChartPaletteFile.Write(picker.FileName, palettes);
            _paletteLibrary.ShowStatus(Strings.Format(Strings.PaletteExportComplete,
                Path.GetFileName(picker.FileName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowPaletteFileError(picker.FileName, title, ex);
        }
    }

    private void ShowPaletteFileError(string path, string title, Exception error)
    {
        MessageDialog.ShowNotice(this, Strings.Format(Strings.PaletteFileError, Path.GetFileName(path),
            error is InvalidDataException ? error.Message : Strings.PaletteFileAccess), title);
    }
}