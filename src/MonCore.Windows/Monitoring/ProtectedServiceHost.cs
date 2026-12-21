// These tasks must start even during cancellation; the worker or bounded shutdown owns cancellation.
// ReSharper disable MethodSupportsCancellation

using System.Diagnostics;

namespace MonCore.Windows.Monitoring;

/// <summary>
/// The lifecycle shared by the privileged network and sensor services: load the protected policy, run the pipe
/// listener, apply power transitions in the order they arrive and stop within a fixed budget. Each service's
/// <c>ServiceBase</c> forwards its callbacks here.
/// </summary>
public sealed class ProtectedServiceHost<TCollectors>(
    ProtectedServiceEndpoint endpoint,
    string name,
    Func<TCollectors, bool, CancellationToken, Task> setSuspended,
    Action requestStop) where TCollectors : class, IAsyncDisposable
{
    // Applies to each stop phase: the listener and power drain, then collector disposal.
    private static readonly TimeSpan StopBudget = TimeSpan.FromSeconds(15);
    private readonly object _state = new();
    private (CancellationTokenSource Lifetime, TCollectors Collectors, Task Run)? _running;
    private Task _powerTransition = Task.CompletedTask;

    /// <summary>True once the listener failed or shutdown did not finish; the service then exits with code 1.</summary>
    public bool Failed { get; private set; }

    internal Task PowerTransition
    {
        get
        {
            lock (_state)
            {
                return _powerTransition;
            }
        }
    }

    public void Start(Func<IReadOnlyCollection<string>, TCollectors> createCollectors,
        Func<IReadOnlyCollection<string>, TCollectors, Func<CancellationToken, Task>> createListener)
    {
        Trace.TraceInformation("Service.Starting");
        try
        {
            var users = ProtectedServicePolicy.LoadAllowedUsers(endpoint);
            ProtectedServiceProcess.ApplySecurity(endpoint, users);
            var collectors = createCollectors(users);
            var lifetime = new CancellationTokenSource();
            Attach(collectors, lifetime, RunAsync(createListener(users, collectors), lifetime.Token));
            Trace.TraceInformation("Service.ListenerStarted");
        }
        catch (Exception exception)
        {
            Trace.TraceError("Service.StartFailed: {0}", exception);
            throw;
        }
    }

    internal void Attach(TCollectors collectors, CancellationTokenSource lifetime, Task run)
    {
        lock (_state)
        {
            _running = (lifetime, collectors, run);
        }
    }

    /// <summary>Queues a suspend or resume behind any running transition, so transitions apply in order.</summary>
    public void SetSuspended(bool suspended)
    {
        Trace.TraceInformation("Service.Power suspended={0}", suspended);
        lock (_state)
        {
            if (_running is not (var lifetime, var collectors, _)) return;
            var token = lifetime.Token;
            _powerTransition = _powerTransition.ContinueWith(
                _ => ApplyPowerStateAsync(collectors, suspended, token),
                CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    /// <summary>Cancels the listener, waits for it and any power transition, then disposes the collectors.</summary>
    public void Stop()
    {
        (CancellationTokenSource Lifetime, TCollectors Collectors, Task Run)? running;
        Task powerTransition;
        lock (_state)
        {
            running = _running;
            powerTransition = _powerTransition;
            _running = null;
            _powerTransition = Task.CompletedTask;
        }

        if (running is not (var lifetime, var collectors, var run)) return;
        Trace.TraceInformation("Service.Stopping");
        lifetime.Cancel();
        try
        {
            if (!Task.WhenAll(run, powerTransition).Wait(StopBudget)) Failed = true;
            collectors.DisposeAsync().AsTask().WaitAsync(StopBudget).GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            Failed = true;
            Trace.TraceError("{0} service shutdown failed: {1}", name, exception);
        }
        finally
        {
            lifetime.Dispose();
            Trace.TraceInformation("Service.Stopped failed={0}", Failed);
        }
    }

    private async Task RunAsync(Func<CancellationToken, Task> listen, CancellationToken token)
    {
        try
        {
            await listen(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Trace.TraceError("{0} service listener failed: {1}", name, exception);
            Failed = true;
            // Do not call OnStop while it is waiting for this task.
            _ = Task.Run(requestStop);
        }
    }

    private async Task ApplyPowerStateAsync(TCollectors collectors, bool suspended, CancellationToken token)
    {
        try
        {
            await setSuspended(collectors, suspended, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            Trace.TraceError("{0} service power transition failed: {1}", name, exception);
        }
    }
}
