using System.Diagnostics;
using MonCore.Monitoring;
#if !WINMON_STORE
using MonCore.Windows.Monitoring;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Diagnostics.Tracing;
#endif

namespace WinMon.Monitoring;

internal static class WindowsIncidentDiskTrace
{
    internal static Task<IncidentDiskTrace> CaptureAsync(string volume, CancellationToken token)
    {
#if WINMON_STORE
        return Task.FromResult(IncidentDiskTrace.Missing(volume, IncidentDiskTraceStatus.Unavailable));
#else
        if (Interlocked.Exchange(ref _active, 1) != 0)
            return Task.FromResult(IncidentDiskTrace.Missing(volume, IncidentDiskTraceStatus.Busy));
        return CaptureWithinBudgetAsync(volume, token);
#endif
    }

#if !WINMON_STORE
    private static int _active;

    private static async Task<IncidentDiskTrace> CaptureWithinBudgetAsync(string volume, CancellationToken token)
    {
        // Keep the single-session slot with the worker, including during any delayed native cleanup.
        var work = Task.Run(async () =>
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                return await CaptureCoreAsync(volume, budget.Token).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                return IncidentDiskTrace.Missing(volume, IncidentDiskTraceStatus.RequiresAdministrator);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("WinMon disk trace is unavailable: {0}", ex.GetType().Name);
                return IncidentDiskTrace.Missing(volume, IncidentDiskTraceStatus.Unavailable);
            }
            finally
            {
                Volatile.Write(ref _active, 0);
            }
        });
        try
        {
            return await work.WaitAsync(TimeSpan.FromSeconds(12)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return IncidentDiskTrace.Missing(volume, IncidentDiskTraceStatus.Unavailable);
        }
    }

    private static async Task<IncidentDiskTrace> CaptureCoreAsync(string volume, CancellationToken token)
    {
        if (token.IsCancellationRequested)
            return IncidentDiskTrace.Missing(volume, IncidentDiskTraceStatus.Unavailable);
        if (TraceEventSession.IsElevated() != true)
            return IncidentDiskTrace.Missing(volume, IncidentDiskTraceStatus.RequiresAdministrator);
        var path = @"\\.\" + volume;
        if (!IncidentDiskTrace.IsDriveLetter(volume) ||
            WindowsDiskTemperature.ReadExtent(path) is not { Offset: >= 0, Length: > 0 } extent ||
            extent.Offset > long.MaxValue - extent.Length)
            return IncidentDiskTrace.Missing(volume, IncidentDiskTraceStatus.VolumeUnavailable);
        if (token.IsCancellationRequested)
            return IncidentDiskTrace.Missing(volume, IncidentDiskTraceStatus.Unavailable);

        var ledger = new DiskTraceLedger(extent.Disk, extent.Offset, extent.Length);
        var sessionName = $"WinMonDiskIncident-{Environment.ProcessId}-{Guid.NewGuid():N}";
        using var session = new TraceEventSession(sessionName,
            TraceEventSessionOptions.Create | TraceEventSessionOptions.NoRestartOnCreate)
        {
            StopOnDispose = true,
            BufferSizeMB = 8
        };
        session.EnableKernelProvider(KernelTraceEventParser.Keywords.DiskIO |
                                     KernelTraceEventParser.Keywords.DiskIOInit |
                                     KernelTraceEventParser.Keywords.Process | KernelTraceEventParser.Keywords.Thread);
        var source = session.Source;
        var started = DateTimeOffset.UtcNow;
        var start = Stopwatch.GetTimestamp();
        var deadline = start + IncidentDiskTrace.Seconds * Stopwatch.Frequency;
        var end = deadline;

        // Kernel events use the same QPC clock as Stopwatch, including across wall-clock adjustments.
#pragma warning disable CS0618
        source.Kernel.ProcessStart += data =>
            ledger.ProcessStarted(data.ProcessID, data.UniqueProcessKey, data.ImageFileName, data.TimeStampQPC, false);
        source.Kernel.ProcessDCStart += data =>
            ledger.ProcessStarted(data.ProcessID, data.UniqueProcessKey, data.ImageFileName, data.TimeStampQPC, true);
        source.Kernel.ProcessStop +=
            data => ledger.ProcessStopped(data.ProcessID, data.UniqueProcessKey, data.TimeStampQPC);
        source.Kernel.DiskIOReadInit += data => Issued(data, false);
        source.Kernel.DiskIOWriteInit += data => Issued(data, true);
        source.Kernel.DiskIOFlushBuffers += data => ledger.Issued(data.Irp, 0, 0, data.TimeStampQPC, false);
        source.Kernel.DiskIORead += data => Completed(data, false);
        source.Kernel.DiskIOWrite += data => Completed(data, true);
        source.AllEvents += _ => ledger.CountEvent();

        void Issued(DiskIOInitTraceData data, bool write)
        {
            if (data.TimeStampQPC >= start && data.TimeStampQPC <= Volatile.Read(ref end))
                ledger.Issued(data.Irp, data.ProcessID, data.ThreadID, data.TimeStampQPC, write);
        }

        void Completed(DiskIOTraceData data, bool write)
        {
            if (data.TimeStampQPC >= start && data.TimeStampQPC <= Volatile.Read(ref end))
                ledger.Completed(data.Irp, data.ThreadID, unchecked((uint)data.DiskNumber), data.ByteOffset,
                    data.TransferSize, data.TimeStampQPC, data.ElapsedTimeMSec, write);
        }
#pragma warning restore CS0618

        var reader = Task.Factory.StartNew(source.Process, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var timer = Task.Delay(TimeSpan.FromSeconds(IncidentDiskTrace.Seconds), token);
        var completed = await Task.WhenAny(timer, reader, ledger.Limit.Task).ConfigureAwait(false);
        var ended = Math.Min(deadline, Stopwatch.GetTimestamp());
        Volatile.Write(ref end, ended);
        var lost = unchecked((uint)session.EventsLost);
        if (!session.Stop(true))
        {
            session.Dispose();
            await ((Task)reader).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            return IncidentDiskTrace.Missing(volume, IncidentDiskTraceStatus.Unavailable);
        }

        await reader.ConfigureAwait(false);
        lost = Math.Max(lost, unchecked((uint)source.EventsLost));
        if (WindowsDiskTemperature.ReadExtent(path) != extent)
            return IncidentDiskTrace.Missing(volume, IncidentDiskTraceStatus.VolumeUnavailable);
        return ledger.Finish(volume, started, started + Stopwatch.GetElapsedTime(start, ended), lost,
            completed != timer || token.IsCancellationRequested);
    }
#endif
}