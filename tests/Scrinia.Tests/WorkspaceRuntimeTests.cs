using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Scrinia.Commands;
using Scrinia.Core;
using Scrinia.Core.Embeddings;
using Scrinia.Core.Models;
using Scrinia.Core.Resilience;
using Scrinia.Core.Search;
using Scrinia.Services;
using Scrinia.TestDoubles;

namespace Scrinia.Tests;

[Collection(GlobalWorkspaceConfigCollection.Name)]
public sealed class WorkspaceRuntimeTests : IDisposable
{
    private static readonly string[] ShutdownOrder = ["maintenance stopped", "drain", "dispose"];
    private readonly string _root = Directory.CreateTempSubdirectory("scrinia_runtime_").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private sealed class Store(string root) : FakeMemoryStore, IDisposable
    {
        public override string WorkspaceRoot => root;
        public int Disposals { get; private set; }
        public void Dispose() => Disposals++;
    }

    private sealed class Provider(Action? onDispose = null) : IEmbeddingProvider, ISearchScoreContributor
    {
        public Action? OnInitialize { get; init; }
        public int Checks { get; private set; }
        public int Disposals { get; private set; }
        public bool IsAvailable { get { Checks++; OnInitialize?.Invoke(); return false; } }
        public int Dimensions => 0;
        public string Signature => "test";
        public Task<float[]?> EmbedAsync(string text, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<string, double>?> ComputeScoresAsync(string query,
            IReadOnlyList<ScopedArtifact> candidates, IMemoryStore store, CancellationToken ct) => throw new NotSupportedException();
        public void Dispose() { Disposals++; onDispose?.Invoke(); }
    }

    private sealed class Logger : ILoggerFactory
    {
        public int Disposals { get; private set; }
        public ILogger CreateLogger(string categoryName) => NullLogger.Instance;
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() => Disposals++;
    }

    [Fact]
    public async Task BorrowedDependencies_AreNotDisposed()
    {
        using var store = new Store(_root);
        using var provider = new Provider();
        using var logger = new Logger();
        var runtime = await WorkspaceRuntimeFactory.OpenAsync(_root, new(), new(
            Store: new(store), Provider: new(provider), LoggerFactory: new(logger),
            SearchContributor: new(null), EventSink: new(null)));
        Assert.Same(store, runtime.Services.Store);
        Assert.Null(runtime.Services.SearchContributor);
        Assert.Null(runtime.Services.EventSink);
        await runtime.DisposeAsync();
        Assert.Equal(0, store.Disposals);
        Assert.Equal(0, provider.Disposals);
        Assert.Equal(0, logger.Disposals);
    }

    [Fact]
    public async Task TransferredAlias_IsDisposedExactlyOnce()
    {
        var provider = new Provider();
        var runtime = await WorkspaceRuntimeFactory.OpenAsync(_root, new(), new(
            Provider: new(provider, true), SearchContributor: new(provider, true)));
        Assert.Same(provider, runtime.Services.SearchContributor);
        await runtime.DisposeAsync();
        await runtime.DisposeAsync();
        Assert.Equal(1, provider.Disposals);
    }

    [Fact]
    public async Task StartupFailure_DisposesOnlyCreatedResources()
    {
        var created = new Store(_root);
        using var cancellation = new CancellationTokenSource();
        using var provider = new Provider { OnInitialize = cancellation.Cancel };
        using var logger = new Logger();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WorkspaceRuntimeFactory.OpenAsync(
            _root, new(), new(Provider: new(provider, true), LoggerFactory: new(logger, true)),
            (_, _, _) => created, cancellation.Token));
        Assert.Equal(1, created.Disposals);
        Assert.Equal(0, provider.Disposals);
        Assert.Equal(0, logger.Disposals);
    }

    [Fact]
    public async Task InitializeTwice_CreatesOnePipeline()
    {
        using var provider = new Provider();
        await using var runtime = await WorkspaceRuntimeFactory.OpenAsync(_root, new(), new(Provider: new(provider)));
        var services = runtime.Services;
        await Task.WhenAll(runtime.InitializeEmbeddingsAsync(), runtime.InitializeEmbeddingsAsync());
        Assert.Same(services, runtime.Services);
        Assert.NotNull(services.SearchContributor);
        Assert.Equal(1, provider.Checks);
    }

    [Fact]
    public async Task DisabledEmbeddings_StayDisabled()
    {
        using var provider = new Provider();
        await using var runtime = await WorkspaceRuntimeFactory.OpenAsync(_root, new(EnableEmbeddings: false),
            new(Provider: new(provider)));
        await runtime.InitializeEmbeddingsAsync();
        Assert.Equal(0, provider.Checks);
        Assert.Null(runtime.Services.EntityContributor);
        Assert.Null(await runtime.ForceReindexAsync());
    }

    [Fact]
    public async Task CapturedRoot_DoesNotFollowWorkspaceSetup()
    {
        const string key = "test:runtime-root";
        string other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        WorkspaceConfig.SetValue(_root, key, "first");
        WorkspaceConfig.SetValue(other, key, "second");
        await using var runtime = await WorkspaceRuntimeFactory.OpenAsync(_root, new(false));
        WorkspaceSetup.OverrideRoot(other);
        try
        {
            Assert.Equal("second", WorkspaceSetup.GetConfigValue(key));
            Assert.Equal("first", runtime.GetConfigValue(key));
            Assert.Equal(_root, runtime.Root);
        }
        finally { WorkspaceSetup.OverrideRoot(null); }
    }

    [Fact]
    public async Task UnregisteredProvider_DoesNotOverwriteLegacyRegistry()
    {
        const string key = "embedding:ollama";
        CircuitBreakerRegistry.TryGet(key, out var prior);
        try
        {
            using var legacy = EmbeddingProviderFactory.Create(new() { Provider = "ollama" }, _root, NullLogger.Instance);
            Assert.True(CircuitBreakerRegistry.TryGet(key, out var originalBreaker));
            WorkspaceConfig.SetValue(_root, "Scrinia:Embeddings:Provider", "ollama");
            await using var runtime = await WorkspaceRuntimeFactory.OpenAsync(_root, new());
            Assert.IsType<CompositeSearchScoreContributor>(runtime.Services.SearchContributor);
            Assert.True(CircuitBreakerRegistry.TryGet(key, out var registeredBreaker));
            Assert.Same(originalBreaker, registeredBreaker);
        }
        finally
        {
            if (prior is null) CircuitBreakerRegistry.Remove(key);
            else CircuitBreakerRegistry.Register(key, prior);
        }
    }

    [Fact]
    public async Task BorrowedStoreRootMismatch_RejectsBeforeInitialization()
    {
        using var store = new Store(Path.Combine(_root, "other"));
        using var provider = new Provider();
        await Assert.ThrowsAsync<ArgumentException>(() => WorkspaceRuntimeFactory.OpenAsync(_root, new(),
            new(Store: new(store), Provider: new(provider))));
        Assert.Equal(0, provider.Checks);
        Assert.Equal(0, store.Disposals);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LaterShutdown_UsesItsOwnDeadlineAndSharesActualCleanup(bool foregroundStillActive)
    {
        var provider = new Provider();
        var runtime = await WorkspaceRuntimeFactory.OpenAsync(_root, new(), new(Provider: new(provider, true)));
        using var lease = runtime.Services.Operations.Enter(default);
        var worker = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.Services.BackgroundWork.Fire(async ct =>
        {
            using var registration = ct.Register(() => cancelled.TrySetResult());
            worker.SetResult(ct);
            await release.Task;
        }, "retained until second caller's deadline");
        var token = await worker.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var backgroundStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var participant = runtime.Services.BackgroundWork.Register(new Flush(() => backgroundStarted.TrySetResult()));
        var first = runtime.ShutdownAsync(Timeout.InfiniteTimeSpan, TimeSpan.Zero);
        try
        {
            if (!foregroundStillActive)
            {
                lease.Dispose();
                await backgroundStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            var second = await runtime.ShutdownAsync(TimeSpan.Zero, TimeSpan.Zero).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(second.Completed);
            Assert.False(first.IsCompleted);
            Assert.Equal(0, provider.Disposals);
            if (foregroundStillActive) Assert.False(token.IsCancellationRequested);
            lease.Dispose();
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(second.Completion.IsCompleted);
            release.SetResult();
            var settled = await first.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Same(second.Completion, settled.Completion);
            Assert.Equal(1, provider.Disposals);
        }
        finally
        {
            lease.Dispose();
            release.TrySetResult();
            await first.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZeroBudgetShutdown_ReturnsWhileParticipantInspectionHoldsGroupLock(bool reusableScanFirst)
    {
        var provider = new Provider();
        await using var runtime = await WorkspaceRuntimeFactory.OpenAsync(_root, new(), new(Provider: new(provider, true)));
        var group = runtime.Services.BackgroundWork;
        var inspecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteringTerminal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var registration = group.Register(new BlockingInspection(inspecting, release));
        group.BeforeTerminalRequestForTests = () => enteringTerminal.TrySetResult();
        var timeout = TimeSpan.FromSeconds(5);
        Task<bool>? reusable = null;
        Task<RuntimeShutdownResult>? first = null;
        RuntimeShutdownResult? observed = null;
        try
        {
            if (reusableScanFirst)
            {
                // Hold the group lock before runtime cleanup even requests terminal completion.
                reusable = group.DrainAsync(timeout);
                await inspecting.Task.WaitAsync(timeout);
            }
            first = runtime.ShutdownAsync(Timeout.InfiniteTimeSpan, TimeSpan.Zero);
            await enteringTerminal.Task.WaitAsync(timeout);
            await inspecting.Task.WaitAsync(timeout);

            // The watchdog also bounds the synchronous portion of ShutdownAsync.
            observed = await Task.Run(() => runtime.ShutdownAsync(TimeSpan.Zero, TimeSpan.Zero))
                .WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(observed.Completed);
            Assert.False(observed.Completion.IsCompleted);
            Assert.Equal(0, provider.Disposals);
        }
        finally
        {
            release.Set();
            group.BeforeTerminalRequestForTests = null;
            if (reusable is not null) await reusable.WaitAsync(timeout);
        }
        var settled = await first.WaitAsync(timeout);
        Assert.Same(observed.Completion, settled.Completion);
        await observed.Completion.WaitAsync(timeout);
        Assert.Equal(1, provider.Disposals);
    }

    private sealed class BlockingInspection(TaskCompletionSource entered, ManualResetEventSlim release) : IBackgroundWorkParticipant
    {
        public bool IsDisposed
        {
            get
            {
                entered.TrySetResult();
                release.Wait();
                return false;
            }
        }

        public bool HasPendingWork => false;
        public Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task ShutdownTimeout_RetainsDependenciesUntilCompletion()
    {
        var store = new Store(_root);
        var provider = new Provider();
        var runtime = await WorkspaceRuntimeFactory.OpenAsync(_root, new(), new(
            Store: new(store, true), Provider: new(provider, true)));
        using var lease = runtime.Services.Operations.Enter(default);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.Services.BackgroundWork.Fire(async ct =>
        {
            using var registration = ct.Register(() => cancelled.TrySetResult());
            await release.Task;
        }, "controlled runtime test");
        var result = await runtime.ShutdownAsync(TimeSpan.Zero, TimeSpan.FromMilliseconds(20));
        try
        {
            Assert.False(result.Completed);
            Assert.False(result.Completion.IsCompleted);
            Assert.True(lease.CancellationToken.IsCancellationRequested);
            Assert.Throws<ObjectDisposedException>(() => runtime.Services.Operations.Enter(default));
            Assert.Equal(0, store.Disposals);
            Assert.Equal(0, provider.Disposals);
            lease.Dispose();
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, provider.Disposals);
            var repeated = await runtime.ShutdownAsync(TimeSpan.Zero, TimeSpan.Zero);
            Assert.Same(result.Completion, repeated.Completion);
        }
        finally
        {
            lease.Dispose();
            release.TrySetResult();
            await result.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(1, store.Disposals);
        Assert.Equal(1, provider.Disposals);
    }

    [Fact]
    public async Task Shutdown_StopsMaintenanceThenDrainsThenDisposes()
    {
        var events = new ConcurrentQueue<string>();
        var provider = new Provider(() => events.Enqueue("dispose"));
        var runtime = await WorkspaceRuntimeFactory.OpenAsync(_root, new(EnableMaintenance: true),
            new(Provider: new(provider, true)));
        Assert.NotNull(runtime.Maintenance);
        using var registration = runtime.Services.BackgroundWork.Register(new Flush(() =>
        {
            events.Enqueue(runtime.Maintenance.AdmissionClosed && !runtime.Maintenance.IsRunning
                ? "maintenance stopped" : "maintenance active");
            events.Enqueue("drain");
        }));
        var result = await runtime.ShutdownAsync(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));
        Assert.True(result.Completed);
        Assert.Equal(ShutdownOrder, events);
    }

    private sealed class Flush(Action action) : IBackgroundWorkParticipant
    {
        public bool IsDisposed => false;
        public bool HasPendingWork => false;
        public Task FlushAsync(CancellationToken ct) { action(); return Task.CompletedTask; }
    }
}
