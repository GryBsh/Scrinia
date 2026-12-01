using Scrinia.Commands;
using Scrinia.Core;
using Scrinia.Core.Embeddings;
using Scrinia.Core.Models;
using Scrinia.Core.Resilience;
using Scrinia.Services;
using Scrinia.Core.Search;

namespace Scrinia.Tests;

/// <summary>
/// Phase 2 Task 2 — verifies the embeddings host extracted from <c>WorkspaceSetup</c>.
/// These exercise the pure network-provider classifier and the containment-safe plugin
/// resolution, both of which must never throw when no plugin is installed.
/// </summary>
[Collection(GlobalWorkspaceConfigCollection.Name)]
public class EmbeddingsHostTests
{
    [Fact]
    public async Task LegacyReindex_UsesRequestedRootAfterAnotherWorkspaceLoads()
    {
        using var a = new TestHelpers.StoreScope();
        var storeA = Assert.IsType<FileMemoryStore>(MemoryStoreContext.Current);
        using var b = new TestHelpers.StoreScope();
        var storeB = Assert.IsType<FileMemoryStore>(MemoryStoreContext.Current);
        var providerA = new ConstantProvider();
        var providerB = new ConstantProvider();
        var priorEntity = EntityGraphScoreContext.Default;
        try
        {
            MemoryStoreContext.Current = storeA;
            await EmbeddingsHost.LoadPluginsAsync(a.WorkspaceDir, new(providerA, true), default);
            MemoryStoreContext.Current = storeB;
            await EmbeddingsHost.LoadPluginsAsync(b.WorkspaceDir, new(providerB, true), default);
            await storeA.StoreAsync(MemoryWrite.Create(MemoryAddress.Parse("/only-a"), ["record A"], new Dictionary<string, IReadOnlyList<string>>(), []));
            await storeB.StoreAsync(MemoryWrite.Create(MemoryAddress.Parse("/only-b"), ["record B"], new Dictionary<string, IReadOnlyList<string>>(), []));
            // A short owned command can target the same workspace while both legacy pipelines remain live.
            Assert.Equal(0, await new ScriniaCommands().List(a.WorkspaceDir, json: true));
            Assert.Same(storeB, MemoryStoreContext.Current);
            Assert.Equal(0, providerA.Disposals);
            MemoryStoreContext.Current = storeA;
            var first = await EmbeddingsHost.ForceReindexAsync(Path.Combine(a.WorkspaceDir, "."), default);
            Assert.Equal(1, first?.Embedded);
            MemoryStoreContext.Current = storeB;
            var second = await EmbeddingsHost.ForceReindexAsync(b.WorkspaceDir);
            Assert.Equal(1, second?.Embedded);
            using var vectorsA = new VectorStore(Path.Combine(a.WorkspaceDir, ".scrinia", "embeddings"), null);
            using var vectorsB = new VectorStore(Path.Combine(b.WorkspaceDir, ".scrinia", "embeddings"), null);
            Assert.Equal("only-a", Assert.Single(vectorsA.GetVectors("local")).Name);
            Assert.Equal("only-b", Assert.Single(vectorsB.GetVectors("local")).Name);
            await Assert.ThrowsAsync<ArgumentException>(() => EmbeddingsHost.ForceReindexAsync(a.WorkspaceDir));
            using var unloaded = new FileMemoryStore(Path.Combine(a.WorkspaceDir, "unloaded"));
            MemoryStoreContext.Current = unloaded;
            Assert.Null(await EmbeddingsHost.ForceReindexAsync(unloaded.WorkspaceRoot));
        }
        finally
        {
            await EmbeddingsHost.CloseLegacySessionsAsync();
            EntityGraphScoreContext.Default = priorEntity;
        }
        Assert.Equal(1, providerA.Disposals);
        Assert.Equal(1, providerB.Disposals);
    }

    private sealed class ConstantProvider : IEmbeddingProvider
    {
        public bool IsAvailable => true;
        public int Dimensions => 2;
        public string Signature => "test:constant";
        public Task<float[]?> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult<float[]?>([1f, 0f]);
        public int Disposals { get; private set; }
        public void Dispose() => Disposals++;
    }

    [Fact]
    public async Task LegacyLoader_RegistersBreakerAndCanInitializeWithoutConfiguredStore()
    {
        const string key = "embedding:ollama";
        CircuitBreakerRegistry.TryGet(key, out var prior);
        var entity = EntityGraphScoreContext.Default;
        using var isolation = new TestHelpers.StoreScope();
        WorkspaceConfig.SetValue(isolation.WorkspaceDir, "Scrinia:Embeddings:Provider", "ollama");
        MemoryStoreContext.Current = null;
        MemoryStoreContext.Default = null;
        try
        {
            CircuitBreakerRegistry.Remove(key);
            await EmbeddingsHost.LoadPluginsAsync(isolation.WorkspaceDir);
            Assert.True(CircuitBreakerRegistry.TryGet(key, out var registered));
            Assert.NotNull(registered);
            Assert.Null(MemoryStoreContext.Current);
            Assert.IsType<CompositeSearchScoreContributor>(SearchContributorContext.Default);
            Assert.Null(await EmbeddingsHost.ForceReindexAsync(isolation.WorkspaceDir));
        }
        finally
        {
            await EmbeddingsHost.CloseLegacySessionsAsync();
            EntityGraphScoreContext.Default = entity;
            if (prior is null) CircuitBreakerRegistry.Remove(key);
            else CircuitBreakerRegistry.Register(key, prior);
        }
    }

    [Fact]
    public void BuildEmbeddingOptions_UsesSuppliedRootResolverOncePerKey()
    {
        var calls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = EmbeddingsHost.BuildEmbeddingOptions(key =>
        {
            Assert.True(calls.Add(key));
            return key == "Scrinia:Embeddings:ChunkSize" ? "2103" : null;
        });
        Assert.Equal(2103, options.ChunkSize);
        Assert.Contains("Scrinia:Embeddings:Provider", calls);
    }

    [Fact]
    public void IsHttpEmbeddingsProvider_RecognizesNetworkProviders()
    {
        Assert.True(EmbeddingsHost.IsHttpEmbeddingsProvider("ollama"));
        Assert.True(EmbeddingsHost.IsHttpEmbeddingsProvider("OpenAI"));
        Assert.True(EmbeddingsHost.IsHttpEmbeddingsProvider("voyageai"));
        Assert.True(EmbeddingsHost.IsHttpEmbeddingsProvider("azure"));
        Assert.True(EmbeddingsHost.IsHttpEmbeddingsProvider("google"));
    }

    [Fact]
    public void IsHttpEmbeddingsProvider_RejectsLocalProviders()
    {
        Assert.False(EmbeddingsHost.IsHttpEmbeddingsProvider("model2vec"));
        Assert.False(EmbeddingsHost.IsHttpEmbeddingsProvider(""));
    }

    [Fact]
    public void ResolveEmbeddingsPluginExe_NullWhenNoPluginInstalled()
    {
        // ResolveEmbeddingsPluginExe reads config via WorkspaceSetup.GetConfigValue, which
        // resolves Root — scope and configure that up so the resolution path is reachable
        // without a plugin installed.
        using var scope = new TestHelpers.StoreScope();
        WorkspaceSetup.Configure(scope.WorkspaceDir);
        // No plugin installed in the test environment — must resolve to null, never throw.
        Assert.Null(EmbeddingsHost.ResolveEmbeddingsPluginExe());
    }
}
