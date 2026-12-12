namespace WinMon.Monitoring;

internal sealed class GpuFanDisplay
{
    private string? _adapter;
    private double? _rpm;
    private DateTimeOffset _readAt;
    private int _misses;

    internal void Observe(string? adapter, double? rpm, DateTimeOffset sampledAt)
    {
        if (string.IsNullOrEmpty(adapter) || _adapter != adapter)
        {
            _adapter = adapter;
            _rpm = null;
        }

        if (!string.IsNullOrEmpty(adapter) && rpm is { } fresh)
        {
            _rpm = fresh;
            _readAt = sampledAt;
            _misses = 0;
        }
        else if (_rpm.HasValue && ++_misses > SensorDisplayHold.MaximumMisses)
        {
            _rpm = null;
        }
    }

    internal double? Read(string? adapter, DateTimeOffset now)
    {
        return _adapter == adapter && now >= _readAt && now - _readAt < SensorDisplayHold.MaximumAge ? _rpm : null;
    }
}
