namespace MonCore.Ai;

/// <summary>Owns the work timeout between human approval steps in an Ask AI turn.</summary>
public sealed class AiRequestBudget(CancellationToken request, TimeProvider clock) : IDisposable
{
    private static readonly TimeSpan WorkTimeout = TimeSpan.FromMinutes(2);
    private CancellationTokenSource? _timeout;
    private CancellationTokenSource? _operation;

    public CancellationToken Token => _operation?.Token ?? request;
    public TimeProvider Clock => clock;

    public void Start()
    {
        request.ThrowIfCancellationRequested();
        _timeout = new CancellationTokenSource(WorkTimeout, clock);
        _operation = CancellationTokenSource.CreateLinkedTokenSource(request, _timeout.Token);
    }

    public void Pause()
    {
        Token.ThrowIfCancellationRequested();
        StopTimer();
    }

    public void Dispose() => StopTimer();

    private void StopTimer()
    {
        _operation?.Dispose();
        _operation = null;
        _timeout?.Dispose();
        _timeout = null;
    }
}
