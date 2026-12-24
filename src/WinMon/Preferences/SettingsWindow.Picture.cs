using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WinMon.Controls;

namespace WinMon.Preferences;

public sealed partial class SettingsWindow
{
    private BitmapSource? _picture;
    private bool _pictureRemoved;
    private Task<bool> _pictureImport = Task.FromResult(true);
    private bool _waitingForPicture;
    private readonly Button _choosePicture = new() { Content = Strings.BackgroundPictureChoose };

    private readonly Button _removePicture = new()
        { Content = Strings.BackgroundPictureRemove, Margin = new Thickness(8, 0, 0, 0) };

    private readonly Slider _pictureOpacity = new()
    {
        Minimum = Controls.BackgroundPicture.MinimumOpacity, Maximum = Controls.BackgroundPicture.MaximumOpacity,
        SmallChange = 5, LargeChange = 5, TickFrequency = 5, IsSnapToTickEnabled = true, Width = 200
    };

    private readonly TextBlock _pictureOpacityText = new()
        { MinWidth = 36, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

    internal Button ChoosePictureButton => _choosePicture;
    internal Button RemovePictureButton => _removePicture;
    internal Slider PictureOpacitySlider => _pictureOpacity;
    internal Func<OpenFileDialog, bool?>? ShowPicturePicker { get; set; }

    /// <summary>A picture chosen here that has not been stored yet; null keeps or removes the saved one.</summary>
    internal BitmapSource? NewBackgroundPicture { get; private set; }

    /// <summary>Supply the picture the window already shows, for the preview.</summary>
    internal void ShowBackgroundPicture(BitmapSource? picture)
    {
        _picture = picture;
        UpdatePictureControls();
    }

    private void AddPictureFields(StackPanel page)
    {
        _pictureOpacity.Value = _initialPreferences.BackgroundPictureOpacity;
        _pictureOpacity.Style = (Style)new ResourceDictionary
        {
            Source = new Uri("/WinMon;component/Preferences/SettingsTabs.xaml", UriKind.Relative)
        }["SettingsSlider"];
        _pictureOpacity.ToolTip = Strings.BackgroundPictureNote;
        AutomationProperties.SetHelpText(_pictureOpacity, Strings.BackgroundPictureNote);
        _pictureOpacityText.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        foreach (var button in new[] { _choosePicture, _removePicture })
        {
            button.SetResourceReference(BackgroundProperty, "Raised");
            button.SetResourceReference(ForegroundProperty, "Text");
        }

        _choosePicture.Click += (_, _) => ChoosePicture();
        _removePicture.Click += (_, _) =>
        {
            _picture = NewBackgroundPicture = null;
            _pictureRemoved = true;
            UpdatePictureControls();
            _choosePicture.Focus();
        };
        _pictureOpacity.ValueChanged += (_, _) => UpdatePictureControls();
        page.Children.Add(Field(Strings.BackgroundPicture, Row(_choosePicture, _removePicture)));
        page.Children.Add(Field(Strings.BackgroundPictureOpacity, Row(_pictureOpacity, _pictureOpacityText)));
        // Field names its direct child; the controls inside need their own names.
        AutomationProperties.SetName(_pictureOpacity, Strings.BackgroundPictureOpacity);
        UpdatePictureControls();
        return;

        static ContentControl Row(params UIElement[] children)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var child in children) row.Children.Add(child);
            return new ContentControl { Content = row, Focusable = false };
        }
    }

    private bool HasPicture => _picture is not null ||
                               (!_pictureRemoved && _initialPreferences.BackgroundPicture is not null);

    private void UpdatePictureControls()
    {
        _removePicture.IsEnabled = HasPicture && _choosePicture.IsEnabled;
        _pictureOpacity.IsEnabled = HasPicture;
        _pictureOpacityText.Text = Strings.Format(Strings.PercentInteger, _pictureOpacity.Value);
        UpdateAppearancePreview();
    }

    private void ChoosePicture()
    {
        var picker = new OpenFileDialog
        {
            Title = Strings.BackgroundPicture,
            Filter = $"{Strings.BackgroundPictureFiles}|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic"
        };
        if ((ShowPicturePicker is { } show ? show(picker) : picker.ShowDialog(this)) == true)
            _pictureImport = ImportPictureAsync(picker.FileName);
    }

    /// <summary>Finishes when the last chosen picture has been read or rejected.</summary>
    internal Task PictureImportTask => _pictureImport;

    /// <returns>Whether the picture could be read.</returns>
    private async Task<bool> ImportPictureAsync(string path)
    {
        // The finished import would undo a Remove made meanwhile.
        _choosePicture.IsEnabled = _removePicture.IsEnabled = false;
        try
        {
            var picture = await Task.Run(() => Controls.BackgroundPicture.Read(path));
            if (_closed) return true;
            _picture = NewBackgroundPicture = picture;
            UpdatePictureControls();
            return true;
        }
        catch (Exception ex) when (Controls.BackgroundPicture.IsReadError(ex))
        {
            if (!_closed) MessageDialog.ShowNotice(this, Strings.BackgroundPictureUnreadable, Strings.BackgroundPicture);
            return false;
        }
        finally
        {
            _choosePicture.IsEnabled = true;
            _removePicture.IsEnabled = HasPicture;
        }
    }
}
