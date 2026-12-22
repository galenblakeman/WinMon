using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private readonly SemaphoreSlim _startupSlot = new(1, 1);
    private readonly Func<WindowsStartupInventoryResult> _readStartup = readStartupInventory ?? WindowsStartupInventory.Read;

    [McpServerTool(Name = "get_startup_apps", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Read Windows Run, Run32, RunOnce, Startup folder, packaged app and sign-in or startup scheduled task registrations and enabled, disabled or unknown states. WindowsTask entries belong to Windows and are listed last. Registration is not evidence of startup duration. Commands, file paths and registry locations are excluded.")]
    public async Task<CallToolResult> GetStartupApps(int limit = 50, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 100) return Invalid();
        if (!await _startupSlot.WaitAsync(SlotWait, cancellationToken)) return Busy();
        var worker = Task.Run(() =>
        {
            try
            {
                var inventory = _readStartup();
                var rows = inventory.Entries.OrderBy(entry => entry.Source == WindowsStartupSource.WindowsTask)
                    .ThenBy(entry => entry.State).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    .Take(limit).Select(entry => new StartupRegistrationObservation(
                        entry.Name.IndexOfAny(['/', '\\', ':']) < 0 ? Responses.Text(entry.Name) : null,
                        entry.Source.ToString(), entry.State.ToString())).ToArray();
                return Historical(inventory.Complete ? "ok" : "partial", new StartupInventoryObservation(
                    inventory.Complete, inventory.Entries.Length,
                    inventory.Entries.Count(entry => entry.State == WindowsStartupState.Enabled),
                    inventory.Entries.Count(entry => entry.State == WindowsStartupState.Disabled),
                    inventory.Entries.Count(entry => entry.State == WindowsStartupState.Unknown), rows),
                    rows.Length, inventory.Entries.Length > rows.Length);
            }
            finally
            {
                _startupSlot.Release();
            }
        });
        _ = worker.ContinueWith(task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await worker.WaitAsync(cancellationToken);
    }
}

internal sealed record StartupRegistrationObservation(string? Name, string Source, string State);
internal sealed record StartupInventoryObservation(bool Complete, int Registered, int Enabled, int Disabled, int Unknown,
    StartupRegistrationObservation[] Entries);
