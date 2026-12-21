namespace WinMon.Monitoring;

/// <summary>A scoped replacement for tests; the async-local slot is allocated only when a test overrides.</summary>
internal sealed class TestOverride<T> where T : class
{
    private AsyncLocal<T?>? _slot;

    internal T? Current => Volatile.Read(ref _slot)?.Value;

    internal IDisposable Override(T value)
    {
        var slot = LazyInitializer.EnsureInitialized(ref _slot);
        var previous = slot.Value;
        slot.Value = value;
        return new RestoreScope(slot, previous);
    }

    private sealed class RestoreScope(AsyncLocal<T?> slot, T? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            slot.Value = previous;
            _disposed = true;
        }
    }
}
