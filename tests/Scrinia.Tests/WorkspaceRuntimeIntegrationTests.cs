using System.IO.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Scrinia.Commands;
using Scrinia.Core.Embeddings;
using Scrinia.Core.Models;
using Scrinia.Core.Resilience;
using Scrinia.Mcp;
using Scrinia.Services;
using Scrinia.Core;
using Scrinia.Core.Search;
using Scrinia.TestDoubles;

namespace Scrinia.Tests;

[Collection(GlobalWorkspaceConfigCollection.Name)]
public sealed class WorkspaceRuntimeIntegrationTests
{
    [Fact]
    public async Task ProductionCommands_LeaveLegacyDefaultsUnchanged()
    {
        using var workspace = new TestHelpers.StoreScope();
        var priorStore = MemoryStoreContext.Default;
        var priorOptions = SearchCandidateOptions.Default;
        var poison = new FakeMemoryStore();
        var sentinel = new SearchCandidateOptions(17);
        var sink = new StoredSink();
        var search = new SearchProbe();
        var entity = new EntityGraphScoreContributor();
        var previousEntity = EntityGraphScoreContext.Default;
        var previousBreakers = CircuitBreakerRegistry.GetAll().ToArray();
        try
        {
            MemoryStoreContext.Default = poison;
            SearchCandidateOptions.Default = sentinel;
            SearchContributorContext.Default = search;
            MemoryEventSinkContext.Default = sink;
            EntityGraphScoreContext.Default = entity;
            MemoryStoreContext.Current = poison;
            using var provider = new NullEmbeddingProvider();
            var command = new ScriniaCommands { RuntimeOverrides = new(Provider: new(provider)) };
            Assert.Equal(0, await command.Guide(json: true));
            Assert.Equal(1, await command.Search("absent", workspace.WorkspaceDir, json: true));
            Assert.Equal(1, await new ScriniaCommands().List(workspace.WorkspaceDir, json: true));
            Assert.Same(poison, MemoryStoreContext.Default);
            Assert.Same(sentinel, SearchCandidateOptions.Default);
            Assert.Same(search, SearchContributorContext.Default);
            Assert.Same(sink, MemoryEventSinkContext.Default);
            Assert.Same(entity, EntityGraphScoreContext.Default);
            Assert.Same(poison, MemoryStoreContext.Current);
            Assert.Empty(search.CandidateCounts);
            Assert.Empty(sink.Stores);
            Assert.Equal(previousBreakers, CircuitBreakerRegistry.GetAll().ToArray());
        }
        finally
        {
            EntityGraphScoreContext.Default = previousEntity;
            MemoryStoreContext.Default = priorStore;
            SearchCandidateOptions.Default = priorOptions;
        }
    }
    [Fact]
    public async Task TwoConcurrentRuntimes_UseOwnStoresOptionsSinksAndBudgets()
    {
        using var one = new TestHelpers.StoreScope();
        using var two = new TestHelpers.StoreScope();
        WorkspaceConfig.SetValue(one.WorkspaceDir, SearchCandidateOptions.ConfigurationKey, "1");
        WorkspaceConfig.SetValue(two.WorkspaceDir, SearchCandidateOptions.ConfigurationKey, "2");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sinkA = new StoredSink(release.Task);
        var sinkB = new StoredSink(release.Task);
        var searchA = new SearchProbe();
        var searchB = new SearchProbe();
        using var provider = new NullEmbeddingProvider();
        var overridesA = new WorkspaceRuntimeOverrides(Provider: new(provider), EventSink: new(sinkA), SearchContributor: new(searchA));
        var overridesB = new WorkspaceRuntimeOverrides(Provider: new(provider), EventSink: new(sinkB), SearchContributor: new(searchB));
        await using var a = await WorkspaceRuntimeFactory.OpenAsync(one.WorkspaceDir, new(), overridesA);
        await using var b = await WorkspaceRuntimeFactory.OpenAsync(two.WorkspaceDir, new(), overridesB);
        var toolsA = new ScriniaMcpTools(a.Services);
        var toolsB = new ScriniaMcpTools(b.Services);
        var writes = Task.WhenAll(toolsA.MemoryRemember("shared", ["alpha"], "test"),
            toolsB.MemoryRemember("shared", ["bravo!"], "test"));
        try
        {
            await Task.WhenAll(sinkA.Entered.Task, sinkB.Entered.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(writes.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await writes;
        await toolsA.MemoryRemember("other", ["alpha"], "test");
        await toolsB.MemoryRemember("other", ["bravo!"], "test");
        Assert.All(sinkA.Stores, store => Assert.Same(a.Services.Store, store));
        Assert.All(sinkB.Stores, store => Assert.Same(b.Services.Store, store));
        Assert.Equal(2, sinkA.Stores.Count);
        Assert.Equal(2, sinkB.Stores.Count);
        Assert.Equal("alpha", ResponseParser.Parse(await toolsA.MemoryRecall("shared")).Content);
        Assert.Equal("alpha", ResponseParser.Parse(await toolsA.MemoryRecall("shared")).Content);
        Assert.Equal("bravo!", ResponseParser.Parse(await toolsB.MemoryRecall("shared")).Content);
        Assert.Equal(10L, a.Services.SessionBudget.TotalCharsLoaded);
        Assert.Equal(6L, b.Services.SessionBudget.TotalCharsLoaded);
        Assert.Equal(0L, SessionBudget.TotalCharsLoaded);

        // Exercise the direct CLI pipeline as well as injected tools.
        Assert.Equal(0, await new ScriniaCommands { RuntimeOverrides = overridesA }.Search("alpha", one.WorkspaceDir, json: true));
        Assert.Equal(0, await new ScriniaCommands { RuntimeOverrides = overridesB }.Search("bravo", two.WorkspaceDir, json: true));
        Assert.Equal([1], searchA.CandidateCounts);
        Assert.Equal([2], searchB.CandidateCounts);
    }

    [Fact]
    public async Task RootOnlyCommands_DoNotOpenAStore()
    {
        string root = Directory.CreateTempSubdirectory("scrinia-root-only-").FullName;
        try
        {
            var command = new ScriniaCommands { RuntimeOverrides = new(Store: new(new FakeMemoryStore())) };
            Assert.Equal(0, await command.Config(workspaceRoot: root, json: true));
            Assert.Equal(0, await command.Guide(json: true));
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ExceptionalCommand_StillClosesRuntime()
    {
        using var scope = new TestHelpers.StoreScope();
        var store = new ExceptionalStore(scope.WorkspaceDir);
        var command = new ScriniaCommands { RuntimeOverrides = new(Store: new(store, TransferOwnership: true)) };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => command.List(scope.WorkspaceDir));
        Assert.Equal("list failed", error.Message);
        Assert.Equal(1, store.Disposals);
    }

    [Fact]
    public async Task StdioStop_PreservesResourceUriAndPluginLifetime()
    {
        using var scope = new TestHelpers.StoreScope();
        using var provider = new NullEmbeddingProvider();
        using var caller = new PausedPluginCaller();
        var plugin = new McpPluginHost(caller, ["index"]);
        var command = new ScriniaCommands
        {
            RuntimeOverrides = new(Provider: new(provider), EventSink: new(plugin, TransferOwnership: true))
        };
        var requests = new Pipe();
        var responses = new Pipe();
        using var writer = new StreamWriter(requests.Writer.AsStream()) { AutoFlush = true };
        using var reader = new StreamReader(responses.Reader.AsStream());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var serving = command.ServeCoreAsync(scope.WorkspaceDir, true,
            server => server.WithStreamServerTransport(requests.Reader.AsStream(), responses.Writer.AsStream()), timeout.Token);
        try
        {
            await writer.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"fixture","version":"1"}}}""");
            Assert.Contains("serverInfo", await reader.ReadLineAsync(timeout.Token));
            await writer.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await writer.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"resources/templates/list","params":{}}""");
            Assert.Contains("scrinia://memory/{name}", await reader.ReadLineAsync(timeout.Token));
            await writer.WriteLineAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"remember","arguments":{"path":"owned","content":["payload"],"description":"test"}}}""");
            await caller.Entered.Task.WaitAsync(timeout.Token);
            await requests.Writer.CompleteAsync();
            Assert.True(plugin.HasEventSinkCapability);
            Assert.Equal(0, caller.Disposals);
            Assert.False(serving.IsCompleted);
        }
        finally
        {
            caller.Release.TrySetResult();
            await requests.Writer.CompleteAsync();
            await serving.WaitAsync(TimeSpan.FromSeconds(20));
        }
        Assert.False(plugin.HasEventSinkCapability);
        Assert.Equal(0, caller.Disposals);
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, true, 0)]
    [InlineData(true, false, 1)]
    public async Task Consolidate_SelectsEmbeddingsOnTheStoreBeingCompacted(bool eligible, bool dryRun, int expectedChecks)
    {
        using var scope = new TestHelpers.StoreScope();
        if (eligible)
            await new ScriniaMcpTools().MemoryRemember("/sessions/old", ["first", "second"], "test");
        using var provider = new CountingProvider();
        var sink = new StoredSink();
        var command = new ScriniaCommands { RuntimeOverrides = new(Provider: new(provider), EventSink: new(sink)) };
        Assert.Equal(0, await command.Consolidate(scope.WorkspaceDir, dryRun: dryRun, sessionAgeDays: 0, json: true));
        Assert.Equal(expectedChecks, provider.Checks);
        Assert.Equal(expectedChecks, sink.Stores.Count);
        if (expectedChecks > 0) Assert.Equal(scope.WorkspaceDir, Assert.IsType<FileMemoryStore>(sink.Stores[0]).WorkspaceRoot);
    }

    [Fact]
    public async Task FailedPreparation_RetainsCreatedStoreUntilItsWorkSettles()
    {
        using var scope = new TestHelpers.StoreScope();
        var store = new ExceptionalStore(scope.WorkspaceDir);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        BackgroundWorkGroup? work = null;
        var opening = WorkspaceRuntimeFactory.OpenAsync(scope.WorkspaceDir, new(), null,
            (_, _, group) => { work = group; return store; },
            async (preparingStore, ct) =>
            {
                Assert.Same(store, preparingStore);
                work!.Fire(async token =>
                {
                    using var registration = token.Register(() => cancelled.TrySetResult());
                    entered.SetResult();
                    await release.Task;
                }, "preparation work");
                await entered.Task.WaitAsync(ct);
                throw new InvalidDataException("preparation failed");
            }, CancellationToken.None);
        try
        {
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(opening.IsCompleted);
            Assert.Equal(0, store.Disposals);
        }
        finally { release.TrySetResult(); }
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => opening);
        Assert.Equal("preparation failed", error.Message);
        Assert.Equal(1, store.Disposals);
    }

    private sealed class CountingProvider : IEmbeddingProvider
    {
        public int Checks { get; private set; }
        public bool IsAvailable { get { Checks++; return false; } }
        public int Dimensions => 0;
        public string Signature => "offline";
        public Task<float[]?> EmbedAsync(string text, CancellationToken ct = default) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class ExceptionalStore(string root) : FakeMemoryStore, IDisposable
    {
        public override string WorkspaceRoot => root;
        public override List<ScopedArtifact> ListScoped(IReadOnlyList<string>? scopes = null) => throw new InvalidDataException("list failed");
        public int Disposals { get; private set; }
        public void Dispose() => Disposals++;
    }

    private sealed class StoredSink(Task? pause = null) : IMemoryEventSink
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal List<IPluginStore> Stores { get; } = [];
        public Task OnStoredAsync(MemoryAddress address, string[] content, IPluginStore store, CancellationToken ct)
        {
            Stores.Add(store);
            Entered.TrySetResult();
            return pause ?? Task.CompletedTask;
        }
        public Task OnAppendedAsync(MemoryAddress address, string content, IPluginStore store, CancellationToken ct) => throw new NotSupportedException();
        public Task OnForgottenAsync(MemoryAddress address, bool wasDeleted, IPluginStore store, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class SearchProbe : ISearchScoreContributor
    {
        internal List<int> CandidateCounts { get; } = [];
        public Task<IReadOnlyDictionary<string, double>?> ComputeScoresAsync(string query, IReadOnlyList<ScopedArtifact> candidates,
            IMemoryStore store, CancellationToken ct)
        {
            CandidateCounts.Add(candidates.Count);
            return Task.FromResult<IReadOnlyDictionary<string, double>?>(null);
        }
    }

    private sealed class PausedPluginCaller : McpPluginHost.IPluginToolCaller, IDisposable
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Disposals { get; private set; }
        public async Task<string?> CallToolAsync(string tool, IReadOnlyDictionary<string, object?> arguments, CancellationToken ct)
        {
            Assert.Equal("index", tool);
            Entered.TrySetResult();
            await Release.Task;
            return "{}";
        }
        public void Dispose() => Disposals++;
    }
}
