using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MonCore.Monitoring;
using WinMon.Monitoring;

namespace WinMon.Controls;

internal sealed class ProcessDumpDialog : Window
{
    // Dumps being written, used only on the UI thread.
    private static readonly HashSet<Task> Writes = [];

    private bool _writing;

    /// <summary>Completes once no dump is being written. Never throws; each dialog reports its own failure.</summary>
    /// <remarks>
    /// Exiting would end the writing thread inside dbghelp: the dump would be cut short and its temporary file left
    /// in the user's folder. The tray menu can still exit while this modal dialog is open.
    /// </remarks>
    internal static async Task WhenWritesFinishAsync()
    {
        while (Writes.Where(write => !write.IsCompleted).ToArray() is { Length: > 0 } running)
            await Task.WhenAll(running).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing |
                                                       ConfigureAwaitOptions.ContinueOnCapturedContext);
    }

    internal ProcessDumpDialog(ProcessUsage process, Func<bool> canDump,
        Func<string, string?>? choosePath = null, Action<ProcessUsage, string, bool>? writeDump = null)
    {
        Title = Strings.CreateDumpFile;
        Width = 500;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowTheme.Attach(this);
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "Text");
        var layout = new StackPanel { Margin = new Thickness(24) };
        layout.Children.Add(new TextBlock
            { Text = $"{process.Name} (PID {process.ProcessId})", FontWeight = FontWeights.SemiBold });
        layout.Children.Add(new TextBlock
            { Text = Strings.ProcessDumpNote, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) });
        var full = new CheckBox { Content = Strings.ProcessFullDump, Margin = new Thickness(0, 0, 0, 12) };
        layout.Children.Add(full);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        layout.Children.Add(status);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var create = new Button { Content = Strings.CreateDumpFile, MinWidth = 130 };
        ButtonIcon.SetData(create, ButtonIcon.Save);
        var close = new Button
            { Content = Strings.Close, IsCancel = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        ButtonIcon.SetData(close, ButtonIcon.Cancel);
        close.Click += (_, _) => Close();
        buttons.Children.Add(create);
        buttons.Children.Add(close);
        layout.Children.Add(buttons);
        Content = layout;
        Closing += (_, e) => e.Cancel = _writing;
        create.Click += async (_, _) =>
        {
            if (_writing || !canDump())
            {
                status.Text = Strings.ProcessDumpUnavailable;
                return;
            }

            var name = string.Concat(process.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var suggested = $"{name}-{process.ProcessId}-{DateTime.Now:yyyyMMdd-HHmmss}.dmp";
            var path = (choosePath ?? ChoosePath)(suggested);
            if (path is null) return;
            if (!canDump())
            {
                status.Text = Strings.ProcessDumpUnavailable;
                return;
            }

            var fullMemory = full.IsChecked == true;
            _writing = true;
            create.IsEnabled = false;
            close.IsEnabled = false;
            full.IsEnabled = false;
            status.Text = Strings.ProcessDumpWriting;
            var write = Task.Run(() => (writeDump ?? ProcessDumpWriter.Write)(process, path, fullMemory));
            Writes.Add(write);
            try
            {
                await write;
                status.Text = Strings.Format(Strings.ProcessDumpSaved, path);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException
                                           or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                status.Text = Strings.Format(Strings.ProcessDumpFailed, ex.Message);
            }
            finally
            {
                Writes.Remove(write);
                _writing = false;
                close.IsEnabled = true;
                full.IsEnabled = true;
                create.IsEnabled = true;
            }
        };
    }

    private string? ChoosePath(string suggested)
    {
        var save = new SaveFileDialog
        {
            Title = Strings.CreateDumpFile, Filter = Strings.ProcessDumpFilter,
            DefaultExt = ".dmp", AddExtension = true, OverwritePrompt = true, FileName = suggested
        };
        return save.ShowDialog(this) == true ? save.FileName : null;
    }
}
