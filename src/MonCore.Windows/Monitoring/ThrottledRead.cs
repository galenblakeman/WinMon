namespace MonCore.Windows.Monitoring;

/// <summary>Runs at most one background read per interval and returns its result until it is too old.</summary>
/// <remarks>A result is dated when a later call collects it. Reset drops the value and any read still running.</remarks>
internal sealed class ThrottledRead<T>(long interval, long maximumAge, Func<string, Task<T>> start)
{
    private Task<T>? _pending;
    private T? _value;
    private long _observedAt;
    private long _nextRead;
    private bool _discardPending;

    /// <param name="name">What to read next; null collects a finished read without starting another.</param>
    /// <param name="now">The current Stopwatch timestamp.</param>
    internal T? Read(string? name, long now)
    {
        if (_pending is { IsCompleted: true } finished)
        {
            if (finished.IsCompletedSuccessfully && !_discardPending)
            {
                _value = finished.Result;
                _observedAt = now;
            }

            _ = finished.Exception;
            _pending = null;
            _discardPending = false;
        }

        if (_pending is null && name is not null && now >= _nextRead)
        {
            _nextRead = now + interval;
            _pending = start(name);
        }

        return now - _observedAt <= maximumAge ? _value : default;
    }

    internal void Reset()
    {
        _value = default;
        _nextRead = 0;
        _discardPending = _pending is not null;
    }
}
