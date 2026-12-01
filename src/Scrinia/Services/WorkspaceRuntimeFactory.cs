using Microsoft.Extensions.Logging;
using Scrinia.Commands;
using Scrinia.Core;
using Scrinia.Core.Search;
using CoreConfig = Scrinia.Core.Configuration.WorkspaceConfig;

namespace Scrinia.Services;

internal static class WorkspaceRuntimeFactory
{
    private static readonly Lock ExitGate = new();
    private static readonly HashSet<WorkspaceRuntime> Active = [];

    // A single best-effort exit hook. Normal command completion owns the ordered shutdown.
    static WorkspaceRuntimeFactory() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        WorkspaceRuntime[] active;
        lock (ExitGate) active = [.. Active];
        try
        {
            Task.WhenAll(active.Select(async runtime =>
            {
                var result = await runtime.ShutdownAsync(TimeSpan.Zero, TimeSpan.Zero).ConfigureAwait(false);
                await result.Completion.ConfigureAwait(false);
            }).Append(Task.Run(EmbeddingsHost.CloseLegacySessionsAsync))).Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[scrinia:warn] Workspace exit cleanup failed: {error.GetType().Name}");
        }
    };

    internal static void Retire(WorkspaceRuntime runtime) { lock (ExitGate) Active.Remove(runtime); }

    internal static string? GetConfigValue(string root, string key, string? defaultValue = null) =>
        GetConfigValue(() => root, key, defaultValue);

    internal static string? GetConfigValue(Func<string> getRoot, string key, string? defaultValue)
    {
        string? environment = key.Equals(CoreConfig.EnabledKey, StringComparison.OrdinalIgnoreCase)
            ? null : WorkspaceSetup.GetEnvironmentValue(key);
        return environment ?? Commands.WorkspaceConfig.GetValue(getRoot(), key) ?? defaultValue;
    }

    internal static Task<WorkspaceRuntime> OpenAsync(string? workspaceRoot, WorkspaceRuntimeOptions options,
        WorkspaceRuntimeOverrides? overrides = null, CancellationToken ct = default) =>
        OpenAsync(workspaceRoot, options, overrides, prepareEmbeddings: null, ct);

    internal static Task<WorkspaceRuntime> OpenAsync(string? workspaceRoot, WorkspaceRuntimeOptions options,
        WorkspaceRuntimeOverrides? overrides, Func<IMemoryStore, CancellationToken, ValueTask<bool>>? prepareEmbeddings,
        CancellationToken ct) => OpenAsync(workspaceRoot, options, overrides,
            static (root, ranker, group) => StoreFactory.Create(root, ranker, null, group), prepareEmbeddings, ct);

    internal static Task<WorkspaceRuntime> OpenAsync(string? workspaceRoot, WorkspaceRuntimeOptions options,
        WorkspaceRuntimeOverrides? overrides, Func<string, RankerOptions, BackgroundWorkGroup, IMemoryStore> createStore,
        CancellationToken ct = default) => OpenAsync(workspaceRoot, options, overrides, createStore, null, ct);

    internal static async Task<WorkspaceRuntime> OpenAsync(string? workspaceRoot, WorkspaceRuntimeOptions options,
        WorkspaceRuntimeOverrides? overrides, Func<string, RankerOptions, BackgroundWorkGroup, IMemoryStore> createStore,
        Func<IMemoryStore, CancellationToken, ValueTask<bool>>? prepareEmbeddings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = WorkspaceRoot.Resolve(workspaceRoot, Directory.GetCurrentDirectory());
        if (overrides?.Store is { } supplied) ValidateRoot(root, supplied.Value);
        string? Resolve(string key) => GetConfigValue(root, key);
        var owned = new RuntimeResources();
        var group = new BackgroundWorkGroup();
        var operations = new WorkspaceOperationGate();
        MaintenanceScheduler? maintenance = null;
        try
        {
            ILoggerFactory logger = overrides?.LoggerFactory?.Value ?? CreateLoggerFactory();
            if (overrides?.LoggerFactory is null) owned.Created(logger);
            else owned.Transfer(overrides.LoggerFactory);

            IMemoryStore store;
            if (overrides?.Store is { } injected)
            {
                store = injected.Value;
                owned.Transfer(injected);
            }
            else
            {
                store = createStore(root, options.Ranker ?? RankerOptions.FromConfig(Resolve), group);
                owned.Created(store);
                ValidateRoot(root, store);
            }

            owned.Transfer(overrides?.Provider);
            owned.Transfer(overrides?.SearchContributor);
            owned.Transfer(overrides?.EventSink);
            EmbeddingSession? embeddings = null;
            if (options.EnableEmbeddings &&
                (prepareEmbeddings is null || await prepareEmbeddings(store, ct).ConfigureAwait(false)))
            {
                embeddings = await EmbeddingSession.CreateForRuntimeAsync(root, store, Resolve, overrides,
                    logger, ct).ConfigureAwait(false);
                owned.Created(embeddings);
            }

            var services = new WorkspaceServices(store,
                overrides?.SearchContributor is { } search ? search.Value : embeddings?.SearchContributor,
                embeddings?.EntityContributor,
                overrides?.EventSink is { } sink ? sink.Value : embeddings?.EventSink,
                SearchCandidateOptions.Parse(Resolve(SearchCandidateOptions.ConfigurationKey)),
                new SessionBudgetState(), group, operations);
            if (options.EnableMaintenance && store is FileMemoryStore file)
            {
                maintenance = MaintenanceSchedulerHost.Create(root, file, group);
                maintenance.TrySchedule();
            }
            ct.ThrowIfCancellationRequested();
            var runtime = new WorkspaceRuntime(root, services, embeddings, maintenance, owned);
            if (overrides?.Store is { TransferOwnership: true, Value: FileMemoryStore transferred })
                transferred.TransferFactWork(group);
            lock (ExitGate) Active.Add(runtime);
            return runtime;
        }
        catch
        {
            await operations.StopAsync().ConfigureAwait(false);
            if (maintenance is not null)
            {
                await maintenance.StopAsync().ConfigureAwait(false);
                maintenance.Dispose();
            }
            var background = await group.CompleteAsync(TimeSpan.Zero, TimeSpan.Zero).ConfigureAwait(false);
            await background.Completion.ConfigureAwait(false);
            await owned.DisposeAsync(published: false).ConfigureAwait(false);
            throw;
        }
    }

    internal static ILoggerFactory CreateLoggerFactory() => LoggerFactory.Create(builder =>
        builder.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace)
            .SetMinimumLevel(LogLevel.Warning));

    internal static readonly StringComparison RootComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static void ValidateRoot(string root, IMemoryStore store)
    {
        if (!string.Equals(WorkspaceAdmission.CanonicalRoot(root), WorkspaceAdmission.CanonicalRoot(store.WorkspaceRoot),
                RootComparison))
            throw new ArgumentException("The store must belong to the requested workspace.", nameof(store));
    }
}
