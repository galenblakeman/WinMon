using System.Diagnostics;

namespace MonCore.Windows.Monitoring;

public interface IProcessPriorityTarget : IDisposable
{
    long CreationTicks { get; }
    bool HasExited { get; }
    bool IsCritical { get; }
    ProcessPriorityClass PriorityClass { get; }
    void SetPriorityClass(ProcessPriorityClass priority);
}

public static class WindowsProcessPriorityTarget
{
    public static IProcessPriorityTarget Open(int pid) => WindowsProcessControlTarget.OpenPriority(pid);
}
