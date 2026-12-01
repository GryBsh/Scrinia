using System.Text.Json;
using FluentAssertions;
using Scrinia.Core;
using Scrinia.Core.Search;
using Scrinia.Services;
using Xunit;

namespace Scrinia.Tests;

public class McpPluginHostTests
{
    [Fact]
    public void McpPluginHost_ImplementsISearchScoreContributor()
    {
        var host = new McpPluginHost();
        host.Should().BeAssignableTo<ISearchScoreContributor>();
    }

    [Fact]
    public void McpPluginHost_ImplementsIMemoryEventSink()
    {
        var host = new McpPluginHost();
        host.Should().BeAssignableTo<IMemoryEventSink>();
    }

    [Fact]
    public void McpPluginHost_ImplementsIAsyncDisposable()
    {
        var host = new McpPluginHost();
        host.Should().BeAssignableTo<IAsyncDisposable>();
    }

    [Fact]
    public async Task StartAsync_NonExistentExe_ThrowsAndDoesNotCrash()
    {
        var host = new McpPluginHost();

        var act = () => host.StartAsync(
            "/nonexistent/scri-plugin-embeddings",
            Path.GetTempPath(),
            Path.GetTempPath(),
            _ => null,
            CancellationToken.None);

        await act.Should().ThrowAsync<Exception>();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task ComputeScoresAsync_WhenNotStarted_ReturnsNull()
    {
        // A host that was never started (or is degraded) should return null
        // so the caller falls back to BM25-only
        var host = new McpPluginHost();

        var result = await host.ComputeScoresAsync(
            "test query",
            [],
            null!, // store not needed when candidates empty
            CancellationToken.None);

        result.Should().BeNull();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task Disposal_SettlesActiveCallAndKeepsInjectedCallerBorrowed()
    {
        var caller = new BlockingCaller();
        var host = new McpPluginHost(caller, ["index"]);
        var index = host.IndexAsync(Scrinia.Core.Models.MemoryAddress.Parse("/note"), ["one"],
            new Scrinia.TestDoubles.FakeMemoryStore(), default);
        await caller.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task closing = host.DisposeAsync().AsTask();
        try
        {
            await caller.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(closing.IsCompleted);
        }
        finally { caller.Release.TrySetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => index);
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        await host.DisposeAsync();
        Assert.False(host.HasEventSinkCapability);
        Assert.Equal(0, caller.Disposals);
    }

    [Fact]
    public async Task ConnectionRetirement_RetriesPendingCallWithoutCancellingItsOperation()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int initialCalls = 0;
        var original = new DelegateCaller(async (tool, ct) =>
        {
            if (Interlocked.Increment(ref initialCalls) == 1)
            {
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            throw new IOException("connection failed");
        });
        int retries = 0;
        var replacement = new DelegateCaller((tool, ct) =>
        {
            if (tool == "status") return Task.FromResult<string?>(
                """{"protocolVersion":1,"capabilities":["status","search","index","remove"],"providerAvailable":true,"dimensions":2,"vectorStoreSignature":"v1"}""");
            Interlocked.Increment(ref retries);
            return Task.FromResult<string?>("""{"ok":true}""");
        });
        await using var host = new McpPluginHost(original, ["status", "index"], () => replacement);
        var store = new Scrinia.TestDoubles.FakeMemoryStore();
        using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var pending = host.IndexAsync(Scrinia.Core.Models.MemoryAddress.Parse("/pending"), ["a"], store, caller.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var failing = host.IndexAsync(Scrinia.Core.Models.MemoryAddress.Parse("/trigger"), ["b"], store, caller.Token);
        var outcomes = await Task.WhenAll(failing, pending).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(outcomes, outcome => Assert.Equal(Scrinia.Core.Embeddings.EmbeddingIndexOutcome.Indexed, outcome));
        Assert.False(caller.IsCancellationRequested);
        Assert.Equal(2, initialCalls);
        Assert.Equal(2, retries);
    }

    [Fact]
    public async Task Connection_CallerCancellationPropagatesWithoutReconnect()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new DelegateCaller(async (_, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return null;
        });
        int reconnects = 0;
        await using var host = new McpPluginHost(transport, ["index"], () =>
        {
            reconnects++;
            return transport;
        });
        using var cancellation = new CancellationTokenSource();
        var pending = host.IndexAsync(Scrinia.Core.Models.MemoryAddress.Parse("/pending"), ["a"],
            new Scrinia.TestDoubles.FakeMemoryStore(), cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(0, reconnects);
    }

    private sealed class DelegateCaller(Func<string, CancellationToken, Task<string?>> call) : McpPluginHost.IPluginToolCaller
    {
        public Task<string?> CallToolAsync(string tool, IReadOnlyDictionary<string, object?> arguments,
            CancellationToken ct) => call(tool, ct);
    }

    private sealed class BlockingCaller : McpPluginHost.IPluginToolCaller, IDisposable
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Disposals { get; private set; }
        public async Task<string?> CallToolAsync(string tool, IReadOnlyDictionary<string, object?> arguments, CancellationToken ct)
        {
            using var registration = ct.Register(() => Cancelled.TrySetResult());
            Started.TrySetResult();
            await Release.Task;
            ct.ThrowIfCancellationRequested();
            return """{"ok":true}""";
        }
        public void Dispose() => Disposals++;
    }

    [Fact]
    public void PluginClientJsonContext_DeserializesScores()
    {
        var json = """{"local|mem1":0.95,"local|mem2":0.7}""";
        var scores = JsonSerializer.Deserialize(json, PluginClientJsonContext.Default.DictionaryStringDouble);

        scores.Should().NotBeNull();
        scores.Should().HaveCount(2);
        scores!["local|mem1"].Should().BeApproximately(0.95, 0.001);
        scores["local|mem2"].Should().BeApproximately(0.7, 0.001);
    }
}
