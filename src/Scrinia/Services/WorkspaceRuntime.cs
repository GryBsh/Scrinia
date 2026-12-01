using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Scrinia.Core;
using Scrinia.Core.Embeddings;
using Scrinia.Core.Search;

namespace Scrinia.Services;

internal sealed record RuntimeDependency<T>(T Value, bool TransferOwnership = false);
internal sealed record WorkspaceRuntimeOptions(bool EnableEmbeddings = true, bool EnableMaintenance = false, RankerOptions? Ranker = null);
internal sealed record WorkspaceRuntimeOverrides(
    RuntimeDependency<IMemoryStore>? Store = null,
    RuntimeDependency<IEmbeddingProvider>? Provider = null,
    RuntimeDependency<ILoggerFactory>? LoggerFactory = null,
    RuntimeDependency<ISearchScoreContributor?>? SearchContributor = null,
    RuntimeDependency<IMemoryEventSink?>? EventSink = null);
internal sealed record RuntimeShutdownResult(bool Completed, Task Completion);

/// <summary>Resources in acquisition order. Ownership transfers take effect only on successful publication.</summary>
internal sealed class RuntimeResources
{
    private readonly List<(object Resource, bool Created)> _resources = [];
    internal void Created(object resource) => _resources.Add((resource, true));

    internal void Transfer<T>(RuntimeDependency<T>? dependency)
    {
        if (dependency is { TransferOwnership: true, Value: { } resource })
            _resources.Add((resource, false));
    }

    internal async ValueTask DisposeAsync(bool published)
    {
        // Keep the first acquisition of an alias, so a shared logger/store outlives its users.
        object[] owned = _resources.Where(item => published || item.Created)
            .Select(item => item.Resource).Distinct(ReferenceEqualityComparer.Instance).Reverse().ToArray();
        _resources.Clear();
        List<Exception>? errors = null;
        foreach (object resource in owned)
        {
            try
            {
                if (resource is IAsyncDisposable asyncDisposable)
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                else if (resource is IDisposable disposable)
                    disposable.Dispose();
            }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (errors is not null) throw new AggregateException(errors);
    }
}

internal sealed class WorkspaceRuntime(
    string root, WorkspaceServices services, EmbeddingSession? embeddings,
    MaintenanceScheduler? maintenance, RuntimeResources resources) : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private Task<bool>? _completion;
    private readonly TaskCompletionSource _drainDeadline = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal string Root { get; } = root;
    internal WorkspaceServices Services { get; } = services;
    internal MaintenanceScheduler? Maintenance { get; } = maintenance;

    internal string? GetConfigValue(string key, string? defaultValue = null)
    {
        using var lease = Services.Operations.Enter(default);
        return WorkspaceRuntimeFactory.GetConfigValue(Root, key, defaultValue);
    }

    // OpenAsync initializes the fixed pipeline before publishing any consumer references.
    internal Task InitializeEmbeddingsAsync(CancellationToken ct = default)
    {
        using var lease = Services.Operations.Enter(ct);
        return Task.CompletedTask;
    }

    internal async Task<EmbeddingReindexer.Result?> ForceReindexAsync(CancellationToken ct = default)
    {
        using var lease = Services.Operations.Enter(ct);
        return embeddings is null ? null
            : await embeddings.ForceReindexAsync(Services.Store, lease.CancellationToken).ConfigureAwait(false);
    }

    internal Task<RuntimeShutdownResult> ShutdownAsync(TimeSpan drainTimeout, TimeSpan cancellationGrace)
    {
        ValidateTimeout(drainTimeout);
        ValidateTimeout(cancellationGrace);
        var elapsed = Stopwatch.StartNew();
        Task<bool> completion;
        lock (_gate)
        {
            if (_completion is null)
            {
                Task foreground = Services.Operations.StopAsync();
                // Synchronous disposal and cancellation callbacks belong to actual cleanup,
                // outside every caller's independent observation budget.
                _completion = Task.Run(() => CompleteAsync(foreground));
            }
            completion = _completion;
        }
        return ObserveAsync(completion, Remaining(drainTimeout, elapsed), cancellationGrace);
    }

    private async Task<bool> CompleteAsync(Task foreground)
    {
        await foreground.ConfigureAwait(false);
        if (Maintenance is not null)
        {
            await Maintenance.StopAsync().ConfigureAwait(false);
            Maintenance.Dispose();
        }

        // Participant inspection can hold the group lock. Only the cleanup worker enters
        // that lock, including when a deadline expired before background admission closed.
        var terminal = Services.BackgroundWork.CompleteAsync(Timeout.InfiniteTimeSpan, TimeSpan.Zero);
        if (await Task.WhenAny(terminal, _drainDeadline.Task).ConfigureAwait(false) == _drainDeadline.Task)
            Services.BackgroundWork.RequestTerminalCancellation();
        var background = await terminal.ConfigureAwait(false);
        await background.Completion.ConfigureAwait(false);
        try { await resources.DisposeAsync(published: true).ConfigureAwait(false); }
        finally { WorkspaceRuntimeFactory.Retire(this); }
        return background.Completed;
    }

    private static void ValidateTimeout(TimeSpan timeout)
    {
        if (timeout != Timeout.InfiniteTimeSpan &&
            (timeout < TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1))
            throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    private static TimeSpan Remaining(TimeSpan budget, Stopwatch elapsed) =>
        budget == Timeout.InfiniteTimeSpan ? budget : TimeSpan.FromTicks(Math.Max(0L, (budget - elapsed.Elapsed).Ticks));

    private async Task<RuntimeShutdownResult> ObserveAsync(Task<bool> completion, TimeSpan timeout, TimeSpan grace)
    {
        try
        {
            bool drained = await completion.WaitAsync(timeout).ConfigureAwait(false);
            return new(drained, completion);
        }
        catch (TimeoutException) when (!completion.IsFaulted) { }

        _drainDeadline.TrySetResult();
        try { await completion.WaitAsync(grace).ConfigureAwait(false); }
        catch (TimeoutException) when (!completion.IsFaulted) { }
        return new(false, completion);
    }

    public async ValueTask DisposeAsync() =>
        await ShutdownAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2)).ConfigureAwait(false);
}
