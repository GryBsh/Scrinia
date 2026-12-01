namespace Scrinia.Core;

internal interface IBackgroundWorkParticipant
{
    Task FlushAsync(CancellationToken cancellationToken);
    bool IsDisposed { get; }
    bool HasPendingWork { get; }
}

internal interface IBackgroundWorkRegistration : IDisposable
{
    Task UnregisterAsync();
}

/// <summary>
/// Tracks detached background work — currently <see cref="IMemoryEventSink"/> dispatch from the
/// MCP write path — so it can be waited on instead of abandoned.
///
/// <para>Write responses still return without waiting for embedding latency; the difference is
/// that the work is now <em>owned</em>. <see cref="DrainAsync"/> lets the CLI finish outstanding
/// indexing before the process exits (previously a write could return, the user's shell prompt
/// come back, and the process die with vectors half-written), and lets tests wait for a write's
/// side effects instead of racing them.</para>
///
/// <para>Work items receive a shutdown <see cref="CancellationToken"/>. Sinks can back off for a
/// long time — <c>VectorWriteRetry</c> waits 2s + 10s + 30s — so a drain that runs out of patience
/// cancels rather than blocking or abandoning mid-write.</para>
/// </summary>
public static class BackgroundWork
{
    internal static BackgroundWorkGroup LegacyGroup { get; } = new();

    internal static IBackgroundWorkRegistration Register(IBackgroundWorkParticipant participant)
        => LegacyGroup.Register(participant);

    internal static Action? BeforeFinalQuiescenceForTests
    {
        get => LegacyGroup.BeforeFinalQuiescenceForTests;
        set => LegacyGroup.BeforeFinalQuiescenceForTests = value;
    }

    internal static Action<Task<bool>>? BeforeDeferredWorkReleaseForTests
    {
        get => LegacyGroup.BeforeDeferredWorkReleaseForTests;
        set => LegacyGroup.BeforeDeferredWorkReleaseForTests = value;
    }

    internal static Action<bool>? DrainGateWaitObservedForTests
    {
        get => LegacyGroup.DrainGateWaitObservedForTests;
        set => LegacyGroup.DrainGateWaitObservedForTests = value;
    }

    /// <summary>Number of work items currently outstanding. Diagnostics and tests only.</summary>
    public static int InFlightCount => LegacyGroup.InFlightCount;

    /// <summary>Starts and tracks a work item. Faults from the worker are logged to stderr.</summary>
    public static void Fire(Func<CancellationToken, Task> work, string description)
        => LegacyGroup.Fire(work, description);

    /// <summary>Waits for outstanding work and cancels its generation on timeout.</summary>
    public static Task<bool> DrainAsync(TimeSpan timeout) => LegacyGroup.DrainAsync(timeout);
}
