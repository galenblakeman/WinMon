using System.Diagnostics;

namespace MonCore.Windows.Monitoring;

public interface IProcessPriorityTarget : IProcessLifetimeTarget
{
    ProcessPriorityClass PriorityClass { get; }
    void SetPriorityClass(ProcessPriorityClass priority);
}

public static class WindowsProcessPriorityTarget
{
    public static IProcessPriorityTarget Open(int pid) => WindowsProcessControlTarget.OpenPriority(pid);
}
