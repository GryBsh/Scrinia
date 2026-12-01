using Scrinia.Commands;
using Scrinia.Core;
using Scrinia.Core.Resilience;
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
