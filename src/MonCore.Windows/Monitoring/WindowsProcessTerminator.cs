namespace MonCore.Windows.Monitoring;

public interface IProcessTerminationTarget : IProcessLifetimeTarget
{
    void Terminate();
}

public static class WindowsProcessTerminator
{
    public static IProcessTerminationTarget Open(int pid) => WindowsProcessControlTarget.OpenTermination(pid);
}
