using System.Diagnostics;
using Microsoft.Win32;
using WinMon.Monitoring;
using WinMon.Preferences;

namespace WinMon.Updates;

/// <summary>Moves an installed WinMon to its successor, ResourceMon, and then removes WinMon's programs.</summary>
/// <remarks>
/// The installer is pinned by size and hash, so this signed build vouches for it and ResourceMon's own signature
/// format is not needed here. ResourceMon updates itself afterwards. Settings, history and captures are kept.
/// </remarks>
internal sealed class ResourceMonBridge
{
    internal const string Version = "8.3.0";
    internal const string ReleaseNotesUrl =
        "https://github.com/galenblakeman/ResourceMon/releases/tag/v" + Version;
    internal const string ProductId = "{3B8B3844-60A2-48FA-AEAA-5072743B972D}";
    internal const string CliProductId = "{8C69DAA2-DA6F-4952-BBE8-8AD1FDC6E2B9}";
    internal const string McpProductId = "{9A78FCFC-CCEE-4D67-9FFB-CA1DA6E1DDE0}";
    internal const string DesktopProductId = "{D736D24F-6A1E-4FD4-AC66-790F93DC61B4}";

    internal static readonly UpdateAsset Installer = new($"ResourceMon-{Version}-Setup-x64.exe",
        "3ff72cb06762ad2f8dafdcf169f3ba070e94d22ddb79e5c14b4349f02f500f5e", 16317864);
    internal static readonly Uri InstallerUrl =
        new($"https://github.com/galenblakeman/ResourceMon/releases/download/v{Version}/{Installer.Name}");

    /// <summary>WinMon's own uninstaller, which App.OnExit starts once the single-instance mutex is free.</summary>
    internal static ProcessStartInfo? UninstallerOnExit { get; set; }

    internal string UninstallKeys { get; init; } = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    internal string StagingRoot { get; init; } = UpdateClient.UpdateRoot;
    internal Func<ProcessStartInfo, CancellationToken, Task<int>> Run { get; init; } = RunAsync;
    internal Func<bool> IsInstalledCopy { get; init; } = () => UpdateInstallation.IsInstalled(Environment.ProcessPath!);
    internal Func<Task<int>> RemoveServices { get; init; } = () => ServiceUninstallController.RunAsync(false);
    internal Func<bool> IsUpdating { get; init; } = UpdateRuntime.IsUpdating;
    internal Action RemoveStartup { get; init; } = () =>
    {
        // Another copy may own the entry.
        if (StartupRegistration.IsEnabled) StartupRegistration.SetEnabled(false);
    };

    /// <summary>Whether ResourceMon is already here. Its installer would replace a newer version with this one.</summary>
    internal bool IsInstalled => Uninstaller(ProductId) is not null;

    /// <summary>The registered Inno Setup uninstaller of a product, or null when it is not installed.</summary>
    internal string? Uninstaller(string productId)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{UninstallKeys}\{productId}_is1");
        var path = (key?.GetValue("UninstallString") as string)?.Trim().Trim('"');
        return File.Exists(path) ? path : null;
    }

    /// <summary>Opens the downloaded installer and waits for the user to finish it.</summary>
    /// <exception cref="OperationCanceledException">The user closed the installer.</exception>
    internal async Task InstallAsync(string installer, CancellationToken token)
    {
        var code = await Run(Start(installer), token);
        // Inno Setup: 2 is cancelled before installing, and 5 while installing.
        if (code is 2 or 5) throw new OperationCanceledException("ResourceMon Setup was cancelled.");
        if (code != 0 || !IsInstalled)
            throw new IOException($"ResourceMon Setup did not finish; exit code {code}.");
    }

    /// <summary>
    /// Removes the separately installed tools and staged updates, then either arranges for WinMon's own uninstaller
    /// or, for a portable copy, removes what lies outside its folder.
    /// </summary>
    /// <returns>Whether WinMon has an uninstaller to run on exit, and whether every service was removed.</returns>
    internal async Task<(bool Uninstalls, bool ServicesRemoved)> RemoveWinMonAsync(CancellationToken token)
    {
        foreach (var product in new[] { CliProductId, McpProductId })
            if (Uninstaller(product) is { } tool)
                await BestEffortAsync(async () =>
                {
                    var code = await Run(Start(tool, "/SILENT", "/NORESTART"), token);
                    if (code != 0) throw new IOException($"Uninstaller exit code {code}.");
                });

        await BestEffortAsync(() =>
        {
            if (Directory.Exists(StagingRoot) && !IsUpdating()) Directory.Delete(StagingRoot, true);
            return Task.CompletedTask;
        });

        // Interactive: it asks once more, offers to remove the services and reports any that remain.
        if (IsInstalledCopy() && Uninstaller(DesktopProductId) is { } desktop)
        {
            UninstallerOnExit = Start(desktop);
            return (true, true);
        }

        await BestEffortAsync(() =>
        {
            RemoveStartup();
            return Task.CompletedTask;
        });
        var servicesRemoved = false;
        await BestEffortAsync(async () => servicesRemoved = await RemoveServices() == 0);
        return (false, servicesRemoved);
    }

    // ResourceMon is installed by now, so one leftover must not stop the rest of the cleanup.
    private static async Task BestEffortAsync(Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Trace.TraceWarning("WinMon removal step failed: {0}", ex);
        }
    }

    private static ProcessStartInfo Start(string path, params string[] arguments)
    {
        // A working directory inside WinMon's folder would keep the uninstaller from removing it.
        return new ProcessStartInfo(path, arguments)
            { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() };
    }

    private static async Task<int> RunAsync(ProcessStartInfo start, CancellationToken token)
    {
        using var process = Process.Start(start) ?? throw new IOException("Cannot start " + start.FileName);
        await process.WaitForExitAsync(token);
        return process.ExitCode;
    }
}
