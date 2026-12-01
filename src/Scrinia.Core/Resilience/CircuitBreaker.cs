namespace Scrinia.Core.Resilience;

/// <summary>Configuration for circuit breaker behavior.</summary>
public sealed record CircuitBreakerOptions(int Threshold = 5, int CooldownSeconds = 30);

/// <summary>Circuit breaker states.</summary>
public enum CircuitState { Closed, Open, HalfOpen }

/// <summary>
/// Per-provider circuit breaker. Tracks consecutive failures and prevents
/// calling a dead service.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "The caller owns and disposes the half-open trial. The breaker only tracks its identity.")]
public sealed class CircuitBreaker
{
    private readonly Lock _gate = new();
    private readonly int _threshold;
    private readonly TimeSpan _cooldown;
    private readonly TimeProvider _timeProvider;
    private int _consecutiveFailures;
    private long? _openedAt;
    private HalfOpenTrial? _trial;

    public CircuitBreaker(CircuitBreakerOptions? options = null)
        : this(options, TimeProvider.System) { }

    public CircuitBreaker(CircuitBreakerOptions? options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
        options ??= new CircuitBreakerOptions();
        _threshold = options.Threshold;
        _cooldown = TimeSpan.FromSeconds(options.CooldownSeconds);
    }

    /// <summary>Current circuit state.</summary>
    public CircuitState State
    {
        get
        {
            lock (_gate) return GetState();
        }
    }

    // Read under _gate so each elapsed-time check observes a single opening.
    private CircuitState GetState()
    {
        if (_openedAt is not { } openedAt) return CircuitState.Closed;
        return _timeProvider.GetElapsedTime(openedAt) >= _cooldown ? CircuitState.HalfOpen : CircuitState.Open;
    }

    /// <summary>Check if a request should be allowed. Throws if circuit is open.</summary>
    public void EnsureClosed()
    {
        var state = State;
        if (state == CircuitState.Open)
            throw new CircuitBreakerOpenException(_cooldown);
    }

    /// <summary>Returns true if the circuit allows a request (closed or half-open).</summary>
    public bool AllowRequest() => State != CircuitState.Open;

    /// <summary>
    /// Admits a closed-circuit request or claims the exclusive half-open probe.
    /// The caller must dispose the returned token on every outcome, including cancellation.
    /// </summary>
    internal HalfOpenTrial? EnterRequest()
    {
        lock (_gate)
        {
            return GetState() switch
            {
                CircuitState.Closed => null,
                CircuitState.HalfOpen when _trial is null => _trial = new HalfOpenTrial(this),
                _ => throw new CircuitBreakerOpenException(_cooldown)
            };
        }
    }

    /// <summary>
    /// Attempts to claim the single half-open trial slot. Returns a non-null <see cref="HalfOpenTrial"/>
    /// token for exactly one caller after cooldown expiry; others get null until the trial is resolved.
    /// <para>
    /// Consumer contract: <c>using var trial = breaker.TryEnterHalfOpen(); if (trial is null) { /* treat
    /// as open */ } else { /* make the probe call; call RecordSuccess/RecordFailure on the outcome; the
    /// using disposes the token to release the slot even on exception/cancellation */ }</c>
    /// </para>
    /// </summary>
    public HalfOpenTrial? TryEnterHalfOpen()
    {
        lock (_gate)
        {
            if (GetState() != CircuitState.HalfOpen || _trial is not null) return null;
            return _trial = new HalfOpenTrial(this);
        }
    }

    /// <summary>Record a successful operation. Resets failure count, closes circuit.</summary>
    /// <remarks>The half-open trial slot is released by disposing the <see cref="HalfOpenTrial"/> token, not here.</remarks>
    public void RecordSuccess()
    {
        lock (_gate)
        {
            _consecutiveFailures = 0;
            _openedAt = null;
        }
    }

    /// <summary>Record a failed operation. Opens circuit if threshold reached.</summary>
    /// <remarks>The half-open trial slot is released by disposing the <see cref="HalfOpenTrial"/> token, not here.</remarks>
    public void RecordFailure()
    {
        lock (_gate)
        {
            if (++_consecutiveFailures >= _threshold)
                _openedAt = _timeProvider.GetTimestamp();
        }
    }

    /// <summary>Manually reset the circuit to closed state.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _consecutiveFailures = 0;
            _openedAt = null;
            _trial = null;
        }
    }

    private void ReleaseTrial(HalfOpenTrial trial)
    {
        lock (_gate)
        {
            // Reset may already have admitted a different trial.
            if (_trial == trial) _trial = null;
        }
    }

    /// <summary>
    /// RAII token representing ownership of the single half-open trial slot. Disposing the token
    /// releases the slot exactly once, regardless of whether the probe succeeded, failed, threw,
    /// or was cancelled.
    /// </summary>
    public sealed class HalfOpenTrial : IDisposable
    {
        private CircuitBreaker? _owner;

        internal HalfOpenTrial(CircuitBreaker owner) => _owner = owner;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.ReleaseTrial(this);
    }
}

/// <summary>Thrown when a circuit breaker is open and rejecting requests.</summary>
public sealed class CircuitBreakerOpenException : Exception
{
    public TimeSpan Cooldown { get; }

    public CircuitBreakerOpenException(TimeSpan cooldown)
        : base($"Circuit breaker is open. Retry after {cooldown.TotalSeconds:F0}s cooldown.")
    {
        Cooldown = cooldown;
    }
}
