using Microsoft.Extensions.Logging;
using Scrinia.Commands;
using Scrinia.Core;
using Scrinia.Core.Configuration;
using Scrinia.Core.Embeddings;
using Scrinia.Core.Search;

namespace Scrinia.Services;

/// <summary>One workspace's embedding pipeline. Contributors borrow its provider, client, and vectors.</summary>
internal sealed class EmbeddingSession(RuntimeResources owned, string root, ILogger logger, EmbeddingOptions options)
    : IAsyncDisposable
{
    internal string Root { get; } = root;
    private readonly string _directory = Path.Combine(root, ".scrinia", "embeddings");
    private McpPluginHost? _plugin;
    private IEmbeddingProvider? _provider;

    // Legacy builtin/plugin fallback retained an already-installed process search contributor.
    internal bool PreserveLegacySearchOnFallback { get; private set; }

    internal ISearchScoreContributor? SearchContributor { get; private set; } = new PathSegmentScoreContributor();
    internal IMemoryEventSink? EventSink { get; private set; } = new MaintenanceEventSink();
    internal EntityGraphScoreContributor? EntityContributor { get; } = new();

    internal static Task<EmbeddingSession> CreateAsync(string root, IMemoryStore store, Func<string, string?> resolve,
        WorkspaceRuntimeOverrides? overrides, CancellationToken ct) =>
        BuildAsync(root, store, resolve, overrides, null, ct);

    // The outer runtime owns every transferred override. Standalone sessions instead acquire
    // their logger and transferred embedding dependencies here.
    internal static Task<EmbeddingSession> CreateForRuntimeAsync(string root, IMemoryStore store,
        Func<string, string?> resolve, WorkspaceRuntimeOverrides? overrides, ILoggerFactory logger, CancellationToken ct) =>
        BuildAsync(root, store, resolve, overrides, logger, ct);

    internal static Task<EmbeddingSession> CreateLegacyAsync(string root, IMemoryStore? store,
        Func<string, string?> resolve, WorkspaceRuntimeOverrides? overrides, CancellationToken ct) =>
        BuildAsync(root, store, resolve, overrides, null, ct, legacyRegistration: true);

    private static async Task<EmbeddingSession> BuildAsync(string root, IMemoryStore? store, Func<string, string?> resolve,
        WorkspaceRuntimeOverrides? overrides, ILoggerFactory? runtimeLogger, CancellationToken ct, bool legacyRegistration = false)
    {
        var owned = new RuntimeResources();
        try
        {
            ct.ThrowIfCancellationRequested();
            root = WorkspaceAdmission.CanonicalRoot(root);
            if (store is not null) WorkspaceRuntimeFactory.ValidateRoot(root, store);
            ILoggerFactory factory = runtimeLogger ?? overrides?.LoggerFactory?.Value ?? WorkspaceRuntimeFactory.CreateLoggerFactory();
            if (runtimeLogger is null)
            {
                if (overrides?.LoggerFactory is null) owned.Created(factory);
                else owned.Transfer(overrides.LoggerFactory);
                owned.Transfer(overrides?.Provider);
                owned.Transfer(overrides?.SearchContributor);
                owned.Transfer(overrides?.EventSink);
            }

            // The typed settings and child launch contract overlap. Resolve even an absent
            // value once so both consumers see the same effective setting.
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            string? ResolveOnce(string key) =>
                values.TryGetValue(key, out var value) ? value : values[key] = resolve(key);
            var options = EmbeddingsHost.BuildEmbeddingOptions(ResolveOnce);
            var session = new EmbeddingSession(owned, root,
                factory.CreateLogger("Scrinia.Embeddings"), options);

            if (overrides?.Provider is { } injected)
                await session.UseProviderAsync(injected.Value, store, ct).ConfigureAwait(false);
            else
                await session.DiscoverAsync(root, store, ResolveOnce, legacyRegistration, ct).ConfigureAwait(false);

            if (overrides?.SearchContributor is { } search) session.SearchContributor = search.Value;
            if (overrides?.EventSink is { } sink) session.EventSink = sink.Value;
            ct.ThrowIfCancellationRequested();
            return session;
        }
        catch
        {
            await owned.DisposeAsync(published: false).ConfigureAwait(false);
            throw;
        }
    }

    private async Task DiscoverAsync(string root, IMemoryStore? store, Func<string, string?> resolve,
        bool legacyRegistration, CancellationToken ct)
    {
        string modelsDir = Path.Combine(UserHome.Resolve(), "models");
        bool localProvider = options.Provider.Equals("model2vec", StringComparison.OrdinalIgnoreCase);
        PreserveLegacySearchOnFallback = localProvider;
        string? executable = localProvider ? EmbeddingsHost.ResolveEmbeddingsPluginExe(resolve) : null;
        if (executable is not null)
        {
            Console.Error.WriteLine("[scrinia:info] Embeddings plugin exe detected — skipping built-in Model2Vec.");
            VerifiedModelDownloader.PrepareModelDirectory(modelsDir);
            var plugin = new McpPluginHost();
            try
            {
                await plugin.StartAsync(executable, Path.Combine(root, ".scrinia"), modelsDir, resolve, ct)
                    .ConfigureAwait(false);
                if (plugin.HasSearchCapability || plugin.HasEventSinkCapability)
                {
                    owned.Created(plugin);
                    _plugin = plugin;
                    if (plugin.HasSearchCapability)
                    {
                        PreserveLegacySearchOnFallback = false;
                        SearchContributor = new CompositeSearchScoreContributor(plugin, new PathSegmentScoreContributor());
                    }
                    if (plugin.HasEventSinkCapability)
                        EventSink = new CompositeEventSink([plugin, new MaintenanceEventSink()]);
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning("Embeddings plugin startup failed ({ErrorType}). Using lexical search.", error.GetType().Name);
            }
            finally
            {
                if (_plugin is null) await plugin.DisposeAsync().ConfigureAwait(false);
            }
            return;
        }

        try
        {
            IEmbeddingProvider provider = legacyRegistration
                ? EmbeddingProviderFactory.Create(options, modelsDir, logger)
                : EmbeddingProviderFactory.CreateUnregistered(options, modelsDir, logger);
            owned.Created(provider);
            await UseProviderAsync(provider, store, ct, reportAvailability: true).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning("Embedding initialization failed ({ErrorType}). Using lexical search.", error.GetType().Name);
        }
    }

    private async Task UseProviderAsync(IEmbeddingProvider? provider, IMemoryStore? store, CancellationToken ct,
        bool reportAvailability = false)
    {
        _provider = provider;
        if (provider is null) return;
        bool explicitHttp = EmbeddingsHost.IsHttpEmbeddingsProvider(options.Provider);
        if (!provider.IsAvailable)
        {
            if (reportAvailability)
                Console.Error.WriteLine(explicitHttp
                    ? $"[scrinia:warn] HTTP embeddings provider '{options.Provider}' not available — check Scrinia:Embeddings:* config. Search degrades to BM25-only."
                    : $"[scrinia:info] Built-in embeddings not available (provider={provider.GetType().Name})");
            return;
        }
        if (reportAvailability)
            Console.Error.WriteLine(explicitHttp
                ? $"[scrinia:info] HTTP embeddings ready (provider={options.Provider}, type={provider.GetType().Name}, dims={provider.Dimensions})"
                : $"[scrinia:info] Built-in embeddings ready (provider={provider.GetType().Name}, dims={provider.Dimensions})");

        string signature = ChunkedSignature.Compose(provider.Signature, options.ChunkSize, options.ChunkOverlap);
        var vectors = new VectorStore(_directory, signature);
        owned.Created(vectors);
        SearchContributor = new CompositeSearchScoreContributor(
            new HybridReranker(provider, vectors, options.SemanticWeight), new PathSegmentScoreContributor());
        EventSink = new CompositeEventSink([new MaintenanceEventSink(), new EntityTypingEventHandler(provider),
            new CoreEmbeddingEventHandler(provider, vectors, logger, options)]);
        PreserveLegacySearchOnFallback = false;
        if (store is null) return;
        try
        {
            var result = await EmbeddingReindexer.ReindexIfStaleAsync(store, provider, _directory, logger,
                ReportProgress, ct, options).ConfigureAwait(false);
            if (result is not null)
                Console.Error.WriteLine($"[scrinia:info] Reindex complete: {result.Embedded}/{result.Total} embedded, " +
                    $"{result.Skipped} skipped, {result.Failed} failed.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning("Reindex after model change failed ({ErrorType}).", error.GetType().Name);
        }
    }

    internal async Task<EmbeddingReindexer.Result?> ForceReindexAsync(IMemoryStore store, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        WorkspaceRuntimeFactory.ValidateRoot(Root, store);
        try
        {
            if (_provider is { IsAvailable: true })
                return await EmbeddingReindexer.ForceReindexAsync(store, _provider, _directory, logger,
                    ReportProgress, ct, options).ConfigureAwait(false);
            // A degraded plugin still owns this index and must report its unavailable outcomes.
            if (_plugin is not null)
                return await EmbeddingReindexer.ReindexViaCommandAsync(store, _plugin, logger, ReportProgress, ct)
                    .ConfigureAwait(false);
            Console.Error.WriteLine("[scrinia:warn] Reindex skipped: no embedding provider is available. Run `scri setup` first.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning("Forced reindex failed ({ErrorType}).", error.GetType().Name);
        }
        return null;
    }

    private static void ReportProgress(int done, int total)
    {
        Console.Error.Write($"\r[scrinia] reindexing {done}/{total} memories…");
        if (done == total) Console.Error.WriteLine();
    }

    public ValueTask DisposeAsync() => owned.DisposeAsync(published: true);
}
