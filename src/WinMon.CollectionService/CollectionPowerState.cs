using System.ServiceProcess;

namespace WinMon.CollectionService;

internal sealed class CollectionPowerState
{
    private int _suspended;
    private int _reset;

    internal bool IsSuspended => Volatile.Read(ref _suspended) != 0;
    internal bool TakeReset() => Interlocked.Exchange(ref _reset, 0) != 0;

    internal void Observe(PowerBroadcastStatus status)
    {
        if (status == PowerBroadcastStatus.Suspend) Volatile.Write(ref _suspended, 1);
        if (status is PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeSuspend)
        {
            Interlocked.Exchange(ref _reset, 1);
            Volatile.Write(ref _suspended, 0);
        }
    }
}
