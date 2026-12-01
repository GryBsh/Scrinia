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
            var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            _active++;
            return new WorkspaceOperationLease(this, linked);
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

internal sealed class WorkspaceOperationLease(WorkspaceOperationGate gate, CancellationTokenSource linked) : IDisposable
{
    private WorkspaceOperationGate? _gate = gate;
    internal CancellationToken CancellationToken { get; } = linked.Token;

    public void Dispose()
    {
        var owner = Interlocked.Exchange(ref _gate, null);
        if (owner is null)
            return;
        // Unregister outside the gate lock. An executing cancellation callback may need the gate.
        linked.Dispose();
        owner.Release();
    }
}
