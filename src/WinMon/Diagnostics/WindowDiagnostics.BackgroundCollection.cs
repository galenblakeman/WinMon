using System.Windows;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Diagnostics;

internal sealed partial class WindowDiagnostics
{
    internal async Task CaptureBackgroundCollectionSettingsAsync(SettingsWindow settings, string output,
        CancellationToken token)
    {
        settings.Height = 740;
        settings.ShowSection(SettingsSection.BackgroundCollection);
        settings.ApplyCollectionStatus(new(new(true, false, false, false, false), null, false, false), true);
        settings.BackgroundCollectionCheckBox.IsChecked = true;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enabling = settings.RunCollectionOperationAsync("enable", (_, _) => completion.Task,
            error => throw new InvalidOperationException("The simulated enable failed.", error));
        try
        {
            settings.UpdateLayout();
            await CaptureGalleryVisualAsync((FrameworkElement)settings.Content,
                Path.Combine(output, "feature-background-collection-starting.png"), 1, token);
        }
        finally
        {
            completion.TrySetResult();
            await enabling;
        }
        settings.ApplyCollectionStatus(new(new(true, true, true, false, false), DateTimeOffset.Now, false, true), false);
        settings.BackgroundCollectionCheckBox.IsChecked = false;
        string? failure = null;
        var applied = await settings.RunCollectionOperationAsync("disable", (_, _) =>
            Task.FromException(new NetworkSetupFailedException("prepare", unchecked((int)0x80070002),
                "Could not find file 'C:\\Program Files\\WinMon\\Collection\\installed-files.json'.")),
            error => failure = BackgroundCollectionError.Describe(error));
        if (applied || failure is null || settings.BackgroundCollectionCheckBox.IsChecked != false)
            throw new InvalidOperationException("Failed background disable lost its pending choice or failure details.");
        settings.UpdateLayout();
        await CaptureGalleryVisualAsync((FrameworkElement)settings.Content,
            Path.Combine(output, "feature-background-collection-pending-disable.png"), 1, token);
        var notice = new MessageDialog(Strings.BackgroundCollectionTitle, failure) { Owner = settings };
        try
        {
            notice.Show();
            notice.UpdateLayout();
            await CaptureGalleryVisualAsync((FrameworkElement)notice.Content,
                Path.Combine(output, "feature-background-collection-error.png"), 1, token);
        }
        finally { notice.Close(); }
    }
}
