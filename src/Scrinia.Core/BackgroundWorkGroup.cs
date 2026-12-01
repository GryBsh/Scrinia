namespace Scrinia.Core;

internal sealed record BackgroundShutdownResult(bool Completed, Task Completion);

/// <summary>Tracks one owner's background operations and flush participants.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "CompleteAsync owns terminal cleanup. The drain semaphore has no external wait handle and may still have queued waiters.")]
internal sealed class BackgroundWorkGroup
{
    private readonly Lock _gate = new();
    private CancellationTokenSource _shutdown = new();
    // Reusable drains leave handed-out tokens usable. Retired sources can be collected
    // normally, including on the process-wide legacy group, or disposed on terminal exit.
    private readonly List<WeakReference<CancellationTokenSource>> _retiredSources = [];
    private int _inFlight;
    private readonly HashSet<Registration> _participants = [];
    private readonly SemaphoreSlim _drainGate = new(1, 1);
    private bool _finalizing;
    private readonly Queue<(Func<CancellationToken, Task> Work, string Description)> _deferredWork = [];
    private readonly Queue<Registration> _deferredRegistrations = [];

    // ExecutionContext flows through awaits and child tasks. Invalidate the shared admission
    // when its worker returns so a detached continuation cannot later submit external work.
    private readonly AsyncLocal<Admission?> _worker = new();
    private sealed class Admission { public bool Active = true; }

    private Task<BackgroundShutdownResult>? _terminalRequest;
    private Task? _terminalCancellation;
    private bool _terminalQuiescent;

    private enum FlushResult { Clean, PendingAtCancellation }

    private sealed class Registration(BackgroundWorkGroup owner, IBackgroundWorkParticipant participant) : IBackgroundWorkRegistration
    {
        private IBackgroundWorkParticipant? _participant = participant;
        private int _disposed;

        // Protected by the owning group's gate. An earlier reusable drain can return
        // after grace with its flush still running.
        public int ActiveFlushes { get; set; }

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        public bool TryGetParticipant(out IBackgroundWorkParticipant value)
        {
            if (Volatile.Read(ref _participant) is { } target)
            {
                value = target;
                return true;
            }

            value = null!;
            return false;
        }
        private TaskCompletionSource? _settled;
        public void Dispose() => _ = UnregisterAsync();

        public Task UnregisterAsync()
        {
            lock (owner._gate)
            {
                Interlocked.Exchange(ref _disposed, 1);
                Interlocked.Exchange(ref _participant, null);
                owner._participants.Remove(this);
                if (ActiveFlushes == 0) return Task.CompletedTask;
                return (_settled ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
        }

        public void FinishFlush()
        {
            if (--ActiveFlushes == 0) _settled?.TrySetResult();
        }
    }

    internal IBackgroundWorkRegistration Register(IBackgroundWorkParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        var registration = new Registration(this, participant);
        lock (_gate)
        {
            ThrowIfAdmissionClosed();
            if (_finalizing)
                _deferredRegistrations.Enqueue(registration);
            else
                _participants.Add(registration);
        }
        return registration;
    }

    internal Action? BeforeTerminalRequestForTests { get; set; }
    internal Action? BeforeFinalQuiescenceForTests { get; set; }
    internal Action<Task<bool>>? BeforeDeferredWorkReleaseForTests { get; set; }
    internal Action<bool>? DrainGateWaitObservedForTests { get; set; }

    /// <summary>Number of work items currently outstanding. Diagnostics and tests only.</summary>
    internal int InFlightCount => Volatile.Read(ref _inFlight);

    /// <summary>
    /// Starts <paramref name="work"/> on the thread pool and counts it as outstanding until it
    /// finishes. A work item that faults is logged to stderr and dropped, because a
    /// plugin sink must not be able to take the process down.
    /// </summary>
    /// <param name="work">The work, given a token cancelled when a drain gives up.</param>
    /// <param name="description">Short label used in the stderr warning if the work faults.</param>
    internal void Fire(Func<CancellationToken, Task> work, string description)
    {
        ArgumentNullException.ThrowIfNull(work);

        CancellationToken ct;
        lock (_gate)
        {
            ThrowIfAdmissionClosed();
            if (_finalizing)
            {
                _deferredWork.Enqueue((work, description));
                return;
            }

            ct = _shutdown.Token;
            // Admission and token capture are one synchronized operation. A final drain snapshot
            // cannot pass between reading an empty registry and admitting this work.
            Interlocked.Increment(ref _inFlight);
        }

        StartWork(work, description, ct);
    }

    // Caller holds _gate. Admission closure and the worker's retirement use the same lock.
    private void ThrowIfAdmissionClosed()
        => ObjectDisposedException.ThrowIf(_terminalRequest is not null && _worker.Value is not { Active: true }, this);

    private void StartWork(Func<CancellationToken, Task> work, string description, CancellationToken ct,
        Action? onFinished = null)
    {
        _ = Task.Run(async () =>
        {
            var admission = new Admission();
            _worker.Value = admission;
            try
            {
                await work(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected when a drain expires — the caller already reported the timeout.
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[scrinia:warn] Background work '{description}' failed: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                lock (_gate)
                {
                    admission.Active = false;
                    try { onFinished?.Invoke(); }
                    finally { Interlocked.Decrement(ref _inFlight); }
                }
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Waits for outstanding work to finish, up to <paramref name="timeout"/>.
    /// Returns <see langword="true"/> if everything completed. On expiry, cancels the outstanding
    /// items' token, gives them a brief grace period to unwind, and returns <see langword="false"/>.
    /// </summary>
    internal Task<bool> DrainAsync(TimeSpan timeout)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // A hook installed for a later invocation must not intercept this drain's finalization.
        var beforeDeferredRelease = BeforeDeferredWorkReleaseForTests;
        var drainGateWaitObserved = DrainGateWaitObservedForTests;
        _ = Task.Run(() => CompleteDrainAsync(timeout, completion, beforeDeferredRelease, drainGateWaitObserved));
        return completion.Task;
    }

    /// <summary>Closes external admission immediately. The shared completion task tracks all
    /// admitted work, participant flushes and cancellation callbacks through their actual exit.</summary>
    internal Task<BackgroundShutdownResult> CompleteAsync(TimeSpan timeout, TimeSpan cancellationGrace)
    {
        BeforeTerminalRequestForTests?.Invoke();
        lock (_gate)
            return _terminalRequest ??= ObserveTerminalAsync(Task.Run(DrainToCompletionAsync), timeout, cancellationGrace);
    }

    /// <summary>A later observer reached its deadline. Only an active terminal drain can be cancelled.</summary>
    internal void RequestTerminalCancellation()
    {
        lock (_gate)
        {
            if (_terminalRequest is not null && !_terminalQuiescent)
                _terminalCancellation ??= _shutdown.CancelAsync();
        }
    }

    private async Task<BackgroundShutdownResult> ObserveTerminalAsync(Task completion, TimeSpan timeout, TimeSpan grace)
    {
        try
        {
            await completion.WaitAsync(timeout).ConfigureAwait(false);
            // An overlapping reusable drain can cancel the shared generation first.
            lock (_gate)
                return new(_terminalCancellation is null, completion);
        }
        catch (TimeoutException) when (!completion.IsFaulted)
        {
            lock (_gate)
            {
                if (!_terminalQuiescent)
                    _terminalCancellation ??= _shutdown.CancelAsync();
            }
        }

        try { await completion.WaitAsync(grace).ConfigureAwait(false); }
        catch (TimeoutException) when (!completion.IsFaulted) { }
        return new(false, completion);
    }

    private async Task DrainToCompletionAsync()
    {
        // A reusable drain retains the semaphore through deferred replay. All work accepted
        // at that boundary is visible before the terminal pass can establish quiescence.
        await _drainGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await WaitForEmptyAsync(Timeout.InfiniteTimeSpan, [], [], terminal: true).ConfigureAwait(false);
            Task? cancellation;
            lock (_gate)
                cancellation = _terminalCancellation;
            try
            {
                if (cancellation is not null)
                    await cancellation.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[scrinia:warn] Background work cancellation callback failed: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                lock (_gate)
                {
                    _shutdown.Dispose();
                    foreach (var retired in _retiredSources)
                        if (retired.TryGetTarget(out var source))
                            source.Dispose();
                    _retiredSources.Clear();
                    _participants.Clear();
                }
            }
        }
        finally
        {
            _drainGate.Release();
        }
    }

    private async Task CompleteDrainAsync(
        TimeSpan timeout,
        TaskCompletionSource<bool> completion,
        Action<Task<bool>>? beforeDeferredRelease,
        Action<bool>? drainGateWaitObserved)
    {
        try
        {
            await WaitForDrainAdmissionAsync(drainGateWaitObserved).ConfigureAwait(false);
            bool drained = await DrainCoreAsync(timeout).ConfigureAwait(false);
            // Completion is the public boundary. Deferred work may become eligible afterwards,
            // even before an asynchronously scheduled caller continuation resumes.
            completion.TrySetResult(drained);
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
        finally
        {
            try
            {
                beforeDeferredRelease?.Invoke(completion.Task);
            }
            finally
            {
                try
                {
                    ReleaseDeferredWork();
                }
                finally
                {
                    // Another drain must observe deferred replay before taking its snapshot.
                    _drainGate.Release();
                }
            }
        }
    }

    private async Task<bool> DrainCoreAsync(TimeSpan timeout)
    {
        var scheduled = new HashSet<Registration>();
        var results = new Dictionary<Registration, FlushResult>();
        if (await WaitForEmptyAsync(timeout, scheduled, results).ConfigureAwait(false))
            return true;

        Task cancellation;
        lock (_gate)
        {
            _finalizing = false;
            if (_terminalRequest is null)
            {
                // Later admissions on a reusable group get a fresh token. Work remaining after
                // grace can still use the retired token, which retains its source.
                var expired = _shutdown;
                _retiredSources.RemoveAll(retired => !retired.TryGetTarget(out _));
                _retiredSources.Add(new(expired));
                _shutdown = new CancellationTokenSource();
                cancellation = expired.CancelAsync();
            }
            else
            {
                cancellation = _terminalCancellation ??= _shutdown.CancelAsync();
            }
        }

        await cancellation.ConfigureAwait(false);
        await WaitForEmptyAsync(TimeSpan.FromSeconds(2), scheduled, results).ConfigureAwait(false);
        return false;
    }

    private async Task WaitForDrainAdmissionAsync(Action<bool>? drainGateWaitObserved)
    {
        Task admission = _drainGate.WaitAsync();
        try
        {
            drainGateWaitObserved?.Invoke(admission.IsCompleted);
        }
        finally
        {
            await admission.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Polls until nothing is outstanding or the budget runs out. Polling (rather than awaiting a
    /// snapshot of tasks) is deliberate: work fired <em>while</em> the drain runs must also be
    /// waited for, and a snapshot would miss it.
    /// </summary>
    private async Task<bool> WaitForEmptyAsync(
        TimeSpan budget,
        HashSet<Registration> scheduled,
        Dictionary<Registration, FlushResult> results,
        bool terminal = false)
    {
        long deadline = Environment.TickCount64 + (long)budget.TotalMilliseconds;
        while (true)
        {
            if (ScheduleParticipantsAndCheckForQuiescence(scheduled, results, terminal)) return true;
            if (!terminal && Environment.TickCount64 >= deadline) return false;
            await Task.Delay(10, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private bool ScheduleParticipantsAndCheckForQuiescence(
        HashSet<Registration> scheduled,
        Dictionary<Registration, FlushResult> results,
        bool terminal)
    {
        Registration[] registrations;
        CancellationToken shutdownToken;
        lock (_gate)
        {
            if (_terminalQuiescent) return true;
            registrations = _participants
                .Where(registration => (!terminal || registration.ActiveFlushes == 0)
                    && !registration.IsDisposed
                    && registration.TryGetParticipant(out var participant)
                    && !participant.IsDisposed)
                .Where(registration => !results.TryGetValue(registration, out var result)
                    || result == FlushResult.Clean && registration.TryGetParticipant(out var participant)
                        && participant.HasPendingWork)
                .Where(scheduled.Add)
                .ToArray();
            foreach (var registration in registrations)
                registration.ActiveFlushes++;
            shutdownToken = _shutdown.Token;
            Interlocked.Add(ref _inFlight, registrations.Length);

            if (InFlightCount == 0)
            {
                if (terminal)
                    _terminalQuiescent = true;
                else
                {
                    BeforeFinalQuiescenceForTests?.Invoke();
                    _finalizing = true;
                }
                return true;
            }
        }

        foreach (var registration in registrations)
            StartParticipantFlush(registration, scheduled, results, terminal, shutdownToken);

        return false;
    }

    private void ReleaseDeferredWork()
    {
        (Func<CancellationToken, Task> Work, string Description)[] deferred;
        CancellationToken token;
        lock (_gate)
        {
            _finalizing = false;
            while (_deferredRegistrations.TryDequeue(out var registration))
                if (!registration.IsDisposed)
                    _participants.Add(registration);
            deferred = [.. _deferredWork];
            _deferredWork.Clear();
            if (deferred.Length == 0) return;

            // Already admitted before terminal closure. Replay under the same generation
            // without submitting a new external request.
            token = _shutdown.Token;
            Interlocked.Add(ref _inFlight, deferred.Length);
        }

        foreach (var (work, description) in deferred)
            StartWork(work, description, token);
    }

    private void StartParticipantFlush(
        Registration registration,
        HashSet<Registration> scheduled,
        Dictionary<Registration, FlushResult> results,
        bool terminal,
        CancellationToken shutdownToken)
    {
        StartWork(ct => registration.TryGetParticipant(out var participant) && !participant.IsDisposed
                ? participant.FlushAsync(ct)
                : Task.CompletedTask,
            "participant flush", shutdownToken, () =>
            {
                registration.FinishFlush();
                scheduled.Remove(registration);
                if (!registration.TryGetParticipant(out var participant)) return;

                // A clean flush can acquire fresh work from an admitted worker, even after
                // cancellation. Only suppress retries of data left pending at cancellation.
                if (!participant.HasPendingWork)
                    results[registration] = FlushResult.Clean;
                else if (terminal && shutdownToken.IsCancellationRequested)
                    results[registration] = FlushResult.PendingAtCancellation;
            });
    }
}
