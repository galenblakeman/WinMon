using System.Diagnostics;
using MonCore.Windows.Monitoring;

namespace WinMon.Monitoring;

internal interface IServiceActionOperations
{
    Task ExecuteAsync(string name, string action, int processId, long creationTicks,
        CancellationToken cancellationToken);

    Process? Start(ProcessStartInfo start);
}

internal static class ServiceActionOperations
{
    private static readonly TestOverride<IServiceActionOperations> Overrides = new();
    private static IServiceActionOperations? Current => Overrides.Current;

    internal static Task ExecuteAsync(string name, string action, int processId, long creationTicks,
        CancellationToken cancellationToken)
    {
        var operations = Current;
        return operations is null
            ? WindowsServices.ExecuteAsync(name, action, processId, creationTicks, cancellationToken)
            : operations.ExecuteAsync(name, action, processId, creationTicks, cancellationToken);
    }

    internal static Process? Start(ProcessStartInfo start)
    {
        var operations = Current;
        return operations is null ? Process.Start(start) : operations.Start(start);
    }

    internal static IDisposable OverrideForTests(IServiceActionOperations operations) =>
        Overrides.Override(operations ?? throw new ArgumentNullException(nameof(operations)));
}
