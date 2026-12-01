namespace Scrinia.Core;

/// <summary>Closes admission and waits for the runtime's last operation and cancellation callbacks.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "StopAsync disposes the shutdown source after all leases and cancellation callbacks exit.")]
internal sealed class WorkspaceOperationGate
{
    private readonly Lock _sync = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TaskCompletionSource _leasesReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _active;
    private Task? _stopped;

    internal WorkspaceOperationLease Enter(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_stopped is not null, this);
            cancellationToken.ThrowIfCancellationRequested();
            var lease = new WorkspaceOperationLease(this, cancellationToken, _shutdown.Token);
            _active++;
            return lease;
        }
    }

    internal Task StopAsync()
    {
        lock (_sync)
        {
            if (_stopped is not null)
                return _stopped;
            if (_active == 0)
                _leasesReleased.SetResult();
            return _stopped = StopCoreAsync();
        }
    }

    private async Task StopCoreAsync()
    {
        try
        {
            await Task.WhenAll(_shutdown.CancelAsync(), _leasesReleased.Task).ConfigureAwait(false);
        }
        catch (AggregateException ex)
        {
            Console.Error.WriteLine($"[scrinia:warn] Workspace operation cancellation callback failed: {ex.Message}");
        }
        finally
        {
            _shutdown.Dispose();
        }
    }

    internal void Release()
    {
        lock (_sync)
        {
            if (--_active == 0 && _stopped is not null)
                _leasesReleased.SetResult();
        }
    }
}

internal sealed class WorkspaceOperationLease : IDisposable
{
    private readonly WorkspaceOperationGate _gate;
    private readonly Lock _sync = new();
    private readonly CancellationTokenSource _source = new();
    private readonly CancellationTokenRegistration _callerRegistration;
    private readonly CancellationTokenRegistration _shutdownRegistration;
    private int _activeCancellations;
    private bool _disposed;

    internal WorkspaceOperationLease(WorkspaceOperationGate gate, CancellationToken caller, CancellationToken shutdown)
    {
        _gate = gate;
        CancellationToken = _source.Token;
        _callerRegistration = caller.UnsafeRegister(static state => ((WorkspaceOperationLease)state!).Cancel(), this);
        _shutdownRegistration = shutdown.UnsafeRegister(static state => ((WorkspaceOperationLease)state!).Cancel(), this);
    }

    internal CancellationToken CancellationToken { get; }

    private void Cancel()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _activeCancellations++;
        }
        try
        {
            // Either parent can synchronously execute a callback that ends the owning operation.
            _source.Cancel();
        }
        finally
        {
            bool release;
            lock (_sync)
            {
                _activeCancellations--;
                release = _disposed && _activeCancellations == 0;
            }
            if (release)
                Release();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_activeCancellations != 0)
                return; // The last cancellation dispatcher releases after its callbacks return.
        }
        Release();
    }

    private void Release()
    {
        // A competing parent callback can still be entering Cancel. It observes _disposed
        // before touching the source. Unregister never waits on the current dispatcher.
        _callerRegistration.Unregister();
        _shutdownRegistration.Unregister();
        _source.Dispose();
        _gate.Release();
    }
}
