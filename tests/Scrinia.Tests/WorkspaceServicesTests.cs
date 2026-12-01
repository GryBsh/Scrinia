using ModelContextProtocol;
using Scrinia.Core;
using Scrinia.Core.Models;
using Scrinia.Core.Search;
using Scrinia.Mcp;

namespace Scrinia.Tests;

public sealed class WorkspaceServicesTests
{
    private static WorkspaceServices Services(IMemoryStore store) =>
        new(store, null, null, null, new(SearchCandidateOptions.DefaultCandidateLimit), new(), new(), new());

    [Fact]
    public async Task InjectedNulls_DoNotUseDefaults()
    {
        using var scope = new TestHelpers.StoreScope();
        var poisonSink = new CountingSink();
        var poisonContributor = new CountingContributor();
        MemoryEventSinkContext.RawCurrent = null;
        MemoryEventSinkContext.Default = poisonSink;
        SearchContributorContext.RawCurrent = null;
        SearchContributorContext.Default = poisonContributor;
        var tools = new ScriniaMcpTools(Services(TestHelpers.Store));

        Assert.Equal("success", ResponseParser.Parse(await tools.MemoryRemember("note", ["first"], "Test note.")).Status);
        Assert.Equal("success", ResponseParser.Parse(await tools.MemoryRemember("note", ["second"], "Test note.")).Status);
        Assert.Equal("success", ResponseParser.Parse(await tools.MemorySearch("first")).Status);
        Assert.Equal("success", ResponseParser.Parse(await tools.MemoryCompact("note")).Status);
        Assert.Equal("success", ResponseParser.Parse(await tools.MemoryForget("note")).Status);
        Assert.Equal(0, poisonSink.Calls);
        Assert.Equal(0, poisonContributor.Calls);
    }

    [Fact]
    public async Task SameSession_KeepsBudgetAndEphemerals()
    {
        using var scope = new TestHelpers.StoreScope();
        var services = Services(TestHelpers.Store);
        var tools = new ScriniaMcpTools(services);
        await tools.MemoryRemember("~scratch", ["abcdefgh"], "Test note.");

        Assert.Equal("abcdefgh", ResponseParser.Parse(await tools.MemoryRecall("~scratch")).Content);
        Assert.Equal("abcdefgh", ResponseParser.Parse(await tools.MemoryRecall("~scratch")).Content);
        Assert.Equal(16L, services.SessionBudget.TotalCharsLoaded);
        Assert.Equal(4, services.SessionBudget.EstimatedTokensLoaded);
        Assert.Equal((16L, 4), services.SessionBudget.Breakdown["~SCRATCH"]);
        Assert.Equal(0L, SessionBudget.TotalCharsLoaded);
    }

    [Fact]
    public async Task IndependentSessions_DoNotShareMutableState()
    {
        using var scope = new TestHelpers.StoreScope();
        using var otherStore = new FileMemoryStore(scope.WorkspaceDir);
        var first = Services(TestHelpers.Store);
        var second = Services(otherStore);
        var tools = new ScriniaMcpTools(first);
        await tools.MemoryRemember("~scratch", ["private"], "Test note.");
        await tools.MemoryRecall("~scratch");

        var otherRecall = await new ScriniaMcpTools(second).MemoryRecall("~scratch");
        Assert.Equal("NOT_FOUND", ResponseParser.Parse(otherRecall).ErrorCode);
        Assert.Equal(0L, second.SessionBudget.TotalCharsLoaded);
        Assert.Equal(7L, first.SessionBudget.TotalCharsLoaded);
    }

    [Fact]
    public async Task LegacyConstruction_ResolvesAtInvocation()
    {
        using var first = new TestHelpers.StoreScope();
        var tools = new ScriniaMcpTools();
        using var next = new TestHelpers.StoreScope();
        await new ScriniaMcpTools().MemoryRemember("~later", ["second store"], "Test note.");

        Assert.Equal("second store", ResponseParser.Parse(await tools.MemoryRecall("~later")).Content);
    }

    [Fact]
    public async Task InjectedResource_ReadsItsStoreDespitePoisonDefault()
    {
        using var scope = new TestHelpers.StoreScope();
        var services = Services(TestHelpers.Store);
        var resource = new WorkspaceMemoryResources(services);
        await new ScriniaMcpTools(services).MemoryRemember("~note", ["selected store"], "Test note.");
        Assert.Equal(await ScriniaMcpResources.ReadMemory("~note"), await resource.ReadMemory("~note"));

        using var poison = new TestHelpers.StoreScope();
        await new ScriniaMcpTools().MemoryRemember("~note", ["ambient store"], "Test note.");
        Assert.Equal("selected store", await resource.ReadMemory("~note"));
        Assert.Equal("ambient store", await ScriniaMcpResources.ReadMemory("~note"));
        foreach (string input in new[] { "~missing", "scrinia://invalid" })
        {
            var expected = await Assert.ThrowsAsync<McpException>(() => ScriniaMcpResources.ReadMemory(input));
            var actual = await Assert.ThrowsAsync<McpException>(() => resource.ReadMemory(input));
            Assert.Equal(expected.Message, actual.Message);
        }
        await services.Operations.StopAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => resource.ReadMemory("~note"));
    }

    [Fact]
    public async Task GateStop_RejectsNewCallsButWaitsForActiveLease()
    {
        var gate = new WorkspaceOperationGate();
        using var lease = gate.Enter(CancellationToken.None);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var callback = lease.CancellationToken.Register(() => canceled.SetResult());
        Task stopped = gate.StopAsync();
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Throws<ObjectDisposedException>(() => gate.Enter(CancellationToken.None));
        Assert.False(stopped.IsCompleted);
        Assert.Same(stopped, gate.StopAsync());
        lease.Dispose();
        await stopped.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task GateStop_WaitsForThrowingCancellationCallbackAfterLastLeaseExits()
    {
        var gate = new WorkspaceOperationGate();
        using var lease = gate.Enter(CancellationToken.None);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var callback = lease.CancellationToken.Register(() =>
        {
            lease.Dispose();
            entered.SetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            throw new InvalidOperationException("test callback failed");
        });

        Task stopped = gate.StopAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(stopped.IsCompleted);
        }
        finally { release.Set(); }
        await stopped.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task GateStop_WaitsForCallerCancellationCallbackAfterLastLeaseExits()
    {
        var gate = new WorkspaceOperationGate();
        using var caller = new CancellationTokenSource();
        using var lease = gate.Enter(caller.Token);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var callback = lease.CancellationToken.Register(() =>
        {
            lease.Dispose();
            entered.SetResult();
            release.Wait(TimeSpan.FromSeconds(10));
        });

        Task canceled = caller.CancelAsync();
        Task stopped;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stopped = gate.StopAsync();
            Assert.False(stopped.IsCompleted);
            Assert.False(canceled.IsCompleted);
        }
        finally { release.Set(); }
        await Task.WhenAll(canceled, stopped).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task StoppedRuntime_RejectsAllTenTools()
    {
        using var scope = new TestHelpers.StoreScope();
        var services = Services(TestHelpers.Store);
        var tools = new ScriniaMcpTools(services);
        await services.Operations.StopAsync();
        Func<Task<string>>[] calls =
        [
            () => tools.Guide(), () => tools.MemoryRemember(null, null, ""),
            () => tools.MemoryRecall(null), () => tools.MemorySearch(""), () => tools.MemoryList(),
            () => tools.MemoryForget(null), () => tools.MemoryCompact(null),
            () => tools.MemoryLink(null, null), () => tools.MemoryRestore(), () => tools.Facts("")
        ];
        foreach (var call in calls)
            await Assert.ThrowsAsync<ObjectDisposedException>(call);
    }

    [Fact]
    public async Task ColdPersonaRead_RegistersTransientStoreWithItsOwnGroup()
    {
        using var scope = new TestHelpers.StoreScope();
        await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "old", "private body");
        var legacyDirectory = Directory.CreateDirectory(Path.Combine(scope.WorkspaceDir, ".scrinia", "topics", "misc"));
        string legacyFile = Path.Combine(legacyDirectory.FullName, "untouched.nmp2");
        File.WriteAllText(legacyFile, "old layout");
        var group = new BackgroundWorkGroup();
        using var coldStore = new FileMemoryStore(scope.WorkspaceDir, null, null, null, group);
        var services = Services(coldStore) with { BackgroundWork = group };
        var tools = new ScriniaMcpTools(services);

        Assert.Equal("private body", ResponseParser.Parse(await tools.MemoryRecall("/agent/old")).Content);
        Assert.True(File.Exists(legacyFile));
        // A closed group makes registration in the wrong (open legacy) group observable.
        await services.BackgroundWork.CompleteAsync(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => tools.MemoryRecall("/agent/old"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Search_HoldsLeaseAndUsesWorkspaceLimitAndLinkedToken(bool cancelCaller)
    {
        using var scope = new TestHelpers.StoreScope();
        var contributor = new PausedContributor();
        var services = Services(TestHelpers.Store) with { SearchContributor = contributor, CandidateOptions = new(1) };
        var tools = new ScriniaMcpTools(services);
        await tools.MemoryRemember("/first", ["searchable"], "Test note.");
        await tools.MemoryRemember("/second", ["searchable"], "Test note.");
        using var caller = new CancellationTokenSource();
        var search = tools.MemorySearch("searchable", cancellationToken: caller.Token);
        Task stopped;
        try
        {
            var (candidates, token) = await contributor.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, candidates);
            var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var callback = token.Register(() => canceled.SetResult());
            if (cancelCaller)
            {
                await caller.CancelAsync();
                await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            stopped = services.Operations.StopAsync();
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(stopped.IsCompleted);
        }
        finally { contributor.Release.SetResult(); }
        await search.WaitAsync(TimeSpan.FromSeconds(5));
        await stopped.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class PausedContributor : ISearchScoreContributor
    {
        internal TaskCompletionSource<(int, CancellationToken)> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyDictionary<string, double>?> ComputeScoresAsync(string query,
            IReadOnlyList<ScopedArtifact> candidates, IMemoryStore store, CancellationToken ct)
        {
            Started.SetResult((candidates.Count, ct));
            await Release.Task;
            return null;
        }
    }

    private sealed class CountingSink : IMemoryEventSink
    {
        public int Calls { get; private set; }
        private Task Record() { Calls++; return Task.CompletedTask; }
        public Task OnStoredAsync(MemoryAddress address, string[] content, IPluginStore store, CancellationToken ct) => Record();
        public Task OnAppendedAsync(MemoryAddress address, string content, IPluginStore store, CancellationToken ct) => Record();
        public Task OnForgottenAsync(MemoryAddress address, bool wasDeleted, IPluginStore store, CancellationToken ct) => Record();
    }

    private sealed class CountingContributor : ISearchScoreContributor
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyDictionary<string, double>?> ComputeScoresAsync(string query,
            IReadOnlyList<ScopedArtifact> candidates, IMemoryStore store, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<IReadOnlyDictionary<string, double>?>(null);
        }
    }
}
