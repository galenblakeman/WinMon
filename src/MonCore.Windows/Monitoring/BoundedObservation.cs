using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace MonCore.Windows.Monitoring;

/// <summary>Isolates an optional native read without overlapping calls or replaying late observations.</summary>
internal sealed class BoundedObservation<T>(Func<T> read) : IDisposable where T : class
{
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(25);
    // Shared by every reader of this observation type, including replacement frame sources.
    // Only the worker releases ownership, even after its original source is disposed.
    private static int _inFlight;
    private Task<Observation>? _pending;
    private bool _disposed;

    // Only the sampling thread calls Read/Dispose. The worker exclusively owns the native reader.
    public T? Read()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pending is { IsCompleted: false }) return null;
        // A previous timeout belongs to a different resource sample. Never relabel its result.
        _pending = null;
        if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0) return null;
        try
        {
            _pending = Task.Run(Capture);
        }
        catch
        {
            Interlocked.Exchange(ref _inFlight, 0);
            throw;
        }
        if (!_pending.Wait(Budget)) return null;
        var result = _pending.GetAwaiter().GetResult();
        _pending = null;
        // The sampling thread itself can have been descheduled while waiting.
        if (Stopwatch.GetElapsedTime(result.StartedAt) > Budget) return null;
        result.Error?.Throw();
        return result.Value;
    }

    private Observation Capture()
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            return new Observation(started, read(), null);
        }
        catch (Exception ex)
        {
            // Store failures as data so a timed-out or abandoned task cannot fault unobserved.
            Trace.TraceWarning("Optional {0} collection failed: {1}", typeof(T).Name, ex);
            return new Observation(started, null, ExceptionDispatchInfo.Capture(ex));
        }
        finally
        {
            Interlocked.Exchange(ref _inFlight, 0);
        }
    }

    public void Dispose()
    {
        // Native enumeration cannot be cancelled safely. Its one outstanding worker may finish,
        // but shutdown does not wait on it. The worker retains the shared slot until it exits.
        _disposed = true;
        _pending = null;
    }

    private sealed record Observation(long StartedAt, T? Value, ExceptionDispatchInfo? Error);
}
