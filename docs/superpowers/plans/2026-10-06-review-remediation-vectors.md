# Coherent Vector Mutation Implementation Plan

> Historical plan, preserved during repository cleanup on 2026-12-02. The original
> instructions, status statements and unchecked tasks below record the plan at its
> stated date; they are not a current work queue, completion evidence, or authorization
> to execute it. Consult the current release assessment and later implementation history
> before reusing any proposed step.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Preserve unrelated persisted vectors when independently cached instances or processes mutate the same scope.

**Architecture:** Make the existing scope file lock own a complete fresh-state read/modify/atomic-replace transaction for every persistent vector mutation. Extract private lock-held readers, migration, and writers rather than recursively acquiring locks. Keep ephemeral mutation in memory and publish a new cache snapshot only after a successful persistent replacement.

**Tech Stack:** C#/.NET 10, existing SVF3 format, `FileLock`, `FileRetry`, xUnit and FluentAssertions; the parent plan's shared test process harness.

**Spec:** `docs/superpowers/specs/2026-10-06-review-remediation-design.md`, section 7 and vector acceptance rows.

## Global Constraints

- Execute in the intended isolated verification tree established by the parent remediation plan; preserve the original dirty checkout and user-owned legacy artifacts.
- "Keep `IVectorStore` and `VectorStore` public signatures unchanged."
- "Persistent replacement, upsert, removal, migration publication, and compaction share this sequence": instance scope semaphore, exclusive scope file lock, fresh authoritative disk state, new snapshot, complete atomic replacement, cache publication, release.
- "Do not retain a two-record delete/add append path that can expose a partial mutation on retry."
- "Ephemeral scopes keep in-memory behavior."
- "Derived vectors/facts and unrelated configuration are not part of a bundle rollback manifest." Do not acquire workspace admission while holding vector locks.
- Retain format/signature refusal and quarantine behavior; an unreadable file never becomes an empty write baseline.
- This plan depends on the parent plan's fail-closed `FileLock` repair and process harness. It does not introduce a new lock protocol, vector file format, package, provider, or public API.

## Review Focus

- A warm instance removes a name created by a different writer: reread before deciding the operation is a no-op (Task 1).
- Publication fails after producing a temp file: neither durable vectors nor the attempted cache may change (Task 1).
- A legacy file must move while an exclusive vector lease is held: migration and signature quarantine must not recursively lock (Task 2).
- Cancellation arrives while waiting for the file lock: release the scope semaphore and allow a later successful mutation (Task 2).
- A child process retains an old cache while its peer adds another memory: the later child write preserves the peer's durable vectors (Task 2).

---

## File map and existing seams

- Modify `src/Scrinia.Core/Embeddings/VectorStore.cs`: `UpsertAsync` (~201), `RemoveAsync` (~279), `ReplaceMemoryVectorsAsync` (~360), migration (~582), readers (~650), atomic writer (~943), and compaction (~1046).
- Keep `src/Scrinia.Core/Embeddings/IVectorStore.cs` unchanged.
- Extend `tests/Scrinia.Tests/Embeddings/VectorBatchReplaceTests.cs`: existing `_dir`, `Plan(int)` and disposal; `RewriteFailureInjector` already provides an AsyncLocal failure immediately before publication.
- Create `tests/Scrinia.Tests/Embeddings/VectorMutationOwnershipTests.cs`: cancellation, migration, and process regressions.
- Create `tests/Scrinia.TestProcess/VectorCommands.cs`; extend only the vector dispatch branch of `tests/Scrinia.TestProcess/Program.cs`. Parent task owns project creation and common protocol.
- Modify `docs/architecture/embeddings.md`: current concurrency contract.

Parent-provided process contracts, all in the test harness namespace `Scrinia.TestDoubles` except probe-side types:

```csharp
public static Task<TestProcessRunner> StartAsync(string[] args, CancellationToken ct);
public Task ReadEventAsync(string expected, CancellationToken ct);
public Task SendAsync(string command, CancellationToken ct);
public Task<int> WaitForExitAsync(CancellationToken ct);
public ValueTask DisposeAsync();
// Probe project, internal static TestProcessProtocol:
internal static Task WriteEventAsync(string eventName);
internal static Task WaitForContinueAsync(CancellationToken ct);
```

NDJSON stdout contains `ready`, `entered`, `completed`, or `error` events. Stdin accepts one `continue` line. Each child operation has a 30-second bound; the runner owns process cleanup. Use `ProcessStartInfo.ArgumentList` and hidden, redirected processes in the parent harness; no visible terminal windows or shell-built commands.

### Task 1: Make every persistent mutation use fresh locked state

**Interfaces:**
- Consumes existing public `UpsertAsync(string scope, string name, int? chunkIndex, float[] vector, CancellationToken ct = default)`, `RemoveAsync(string scope, string name, CancellationToken ct = default)`, and `ReplaceMemoryVectorsAsync(string scope, string name, IReadOnlyList<(int? ChunkIndex, float[] Vector)> vectors, CancellationToken ct = default)`.
- Consumes `FileLock.AcquireExclusive(string lockPath, TimeSpan timeout, CancellationToken cancellationToken, ILogger? logger = null)`, already internal to Core; parent fixes fail-closed behavior.
- Produces private `Task MutateScopeAsync(string scope, Func<IReadOnlyList<VectorEntry>, List<VectorEntry>?> mutation, CancellationToken ct)`; null means no content change after inspecting fresh state.
- Produces private `VectorLoadResult TryLoadFromDiskUnderLock(string scope, string path)`, `List<VectorEntry> ReadScopeFileUnderLock(string scope, string path)`, `void MigrateLegacyScopeFileUnderLock(string scope, string path)`, and `Task SaveAsSvf3UnderLockAsync(string scope, string path, List<VectorEntry> vectors, CancellationToken ct)`.
- No public interface or format change. `VectorEntry` remains in `Scrinia.Core.Embeddings.Models`.

- [ ] **Step 1: Add the stale-instance regression to `VectorBatchReplaceTests`.** This fails without any race timing:

```csharp
[Theory]
[InlineData("replace")]
[InlineData("upsert")]
[InlineData("remove")]
public async Task IndependentInstances_MutateFreshScopeState(string operation)
{
    using var a = new VectorStore(_dir, "test");
    using var b = new VectorStore(_dir, "test");
    await a.ReplaceMemoryVectorsAsync("local", "alpha", Plan(2));
    await b.ReplaceMemoryVectorsAsync("local", "beta", Plan(1));

    switch (operation)
    {
        case "replace": await a.ReplaceMemoryVectorsAsync("local", "alpha", Plan(1)); break;
        case "upsert": await a.UpsertAsync("local", "alpha", 1, [9f, 0f, 0f]); break;
        case "remove": await a.RemoveAsync("local", "beta"); break;
    }

    string[] expectedNames = operation == "remove" ? ["alpha"] : ["alpha", "beta"];
    a.GetVectors("local").Select(v => v.Name).Distinct().Should().BeEquivalentTo(expectedNames);
    using var fresh = new VectorStore(_dir, "test");
    fresh.GetVectors("local").Select(v => v.Name).Distinct().Should().BeEquivalentTo(expectedNames);
    fresh.GetVectors("local").Select(v => (v.Name, v.ChunkIndex, v.Vector))
        .Should().BeEquivalentTo(a.GetVectors("local").Select(v => (v.Name, v.ChunkIndex, v.Vector)));
}
```

- [ ] **Step 2: Add failure coverage for all three writers in the same class.** Existing coverage verifies replacement's disk content but not the cache and alternate writers:

```csharp
[Theory]
[InlineData("replace")]
[InlineData("upsert")]
[InlineData("remove")]
public async Task FailedPublication_DoesNotPublishAttemptedCache(string operation)
{
    using var store = new VectorStore(_dir, "test");
    await store.ReplaceMemoryVectorsAsync("local", "note", Plan(2));
    var before = store.GetVectors("local").Select(v => (v.Name, v.ChunkIndex, v.Vector.ToArray())).ToArray();
    VectorStore.RewriteFailureInjector = _ => new IOException("injected publication failure");
    try
    {
        Func<Task> mutate = operation switch
        {
            "replace" => () => store.ReplaceMemoryVectorsAsync("local", "note", Plan(1)),
            "upsert" => () => store.UpsertAsync("local", "note", 1, [9f, 0f, 0f]),
            _ => () => store.RemoveAsync("local", "note"),
        };
        await mutate.Should().ThrowAsync<IOException>();
        store.GetVectors("local").Select(v => (v.Name, v.ChunkIndex, v.Vector))
            .Should().BeEquivalentTo(before);
    }
    finally { VectorStore.RewriteFailureInjector = null; }
    using var fresh = new VectorStore(_dir, "test");
    fresh.GetVectors("local").Select(v => (v.Name, v.ChunkIndex, v.Vector))
        .Should().BeEquivalentTo(before);
}
```

- [ ] **Step 3: Run red.** `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~IndependentInstances_MutateFreshScopeState|FullyQualifiedName~FailedPublication_DoesNotPublishAttemptedCache"`. Expected: stale replacement loses beta; stale removal fails to delete beta; upsert keeps a stale cache and alternate writers bypass the rewrite failure seam.

- [ ] **Step 4: Extract lock-held I/O without changing binary decoding or signature policy.** Move the existing reader's file parsing into `ReadScopeFileUnderLock`; it owns its `FileStream`/`BinaryReader`, but never acquires or disposes the outer `FileLock`. Dispose the stream before quarantine while retaining exclusive ownership. Move migration's destination recheck/move under the caller's existing lock. If a source exists but cannot be migrated/read, return unavailable/refuse a write rather than claiming missing. Move `SaveAsSvf3Async`'s temp serialization/atomic move into the lock-held writer, preserving `RewriteFailureInjector`, temp cleanup, signature bytes, and retries from a fresh temp file.

Read entry points that need migration or quarantine must acquire exclusive admission for those mutations; they must release any shared handle, acquire exclusive ownership, and recheck before changing a file. Do not upgrade or recursively acquire a lock. Plain read-only parsing may retain shared admission. Keep all locking wrappers outside the new lock-held helpers.

- [ ] **Step 5: Make the mutation owner the only persistent write path.** Its control flow is:

```csharp
private async Task MutateScopeAsync(string scope,
    Func<IReadOnlyList<VectorEntry>, List<VectorEntry>?> mutation, CancellationToken ct)
{
    var gate = GetLock(scope);
    await gate.WaitAsync(ct);
    try
    {
        if (MemoryArtifactSource.IsEphemeral(scope))
        {
            var current = _scopeVectors.TryGetValue(scope, out var cached) ? cached : [];
            if (mutation(current) is { } next) _scopeVectors[scope] = next;
            return;
        }

        string path = GetFilePath(scope);
        using var lease = FileLock.AcquireExclusive(GetVectorLockPath(path), TimeSpan.FromSeconds(5), ct);
        var loaded = TryLoadFromDiskUnderLock(scope, path);
        if (!loaded.IsAuthoritative)
            throw new VectorStoreUnavailableException(scope, path);
        var replacement = mutation(loaded.Vectors);
        if (replacement is null)
        {
            _scopeVectors[scope] = loaded.Vectors;
            return;
        }
        ct.ThrowIfCancellationRequested();
        await SaveAsSvf3UnderLockAsync(scope, path, replacement, ct);
        _scopeVectors[scope] = replacement;
    }
    finally { gate.Release(); }
}
```

Delegate upsert's case-insensitive `(name, chunkIndex)` replacement, removal's all-chunks deletion, and batch replacement's existing last-write-wins chunk deduplication to this owner. Preserve their payload and identity semantics. Every successful persistent mutation writes a complete replacement, so compaction is inherent; remove the obsolete append-delete/add call paths and their now-unused compaction counters/helpers rather than retaining a stale-snapshot escape hatch. Existing SVF1/SVF2 readers remain for format compatibility. Do not pass a cached snapshot into a rewrite or an independently locked compaction operation.

- [ ] **Step 6: Correct the existing no-op assertion to the new lock contract.** `BatchReplace_WithNothingToRemoveAndNothingToAdd_TouchesNoFile` currently asserts zero files of any kind. It must allow the coordination `.lock` file while asserting no `vectors.bin`, no temp publication, and no vector content. Otherwise it pressures the implementation to check a warm cache before taking the lock. Rename the test to `BatchReplace_WithNothingToRemoveAndNothingToAdd_PublishesNoVectorFile` and use:

```csharp
Directory.GetFiles(_dir, "vectors.bin", SearchOption.AllDirectories).Should().BeEmpty();
Directory.GetFiles(_dir, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
```

The ephemeral test still requires zero files. A persistent empty batch must load fresh state because another writer may have created the target memory.

- [ ] **Step 7: Run the vector correctness gate.** `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~VectorBatchReplaceTests|FullyQualifiedName~VectorStoreTests|FullyQualifiedName~VectorCandidateLookupTests|FullyQualifiedName~MemoryVectorIndexerTests|FullyQualifiedName~EmbeddingReindexerTests"`. Expected: PASS. Keep legacy-format, signature, shrink, duplicate-index, and separate-scope assertions intact. Update obsolete append-specific test names/comments to describe persisted behavior; never delete those behavior assertions.

- [ ] **Step 8: Commit.** `rtk git add src/Scrinia.Core/Embeddings/VectorStore.cs tests/Scrinia.Tests/Embeddings/VectorBatchReplaceTests.cs tests/Scrinia.Tests/Embeddings/VectorStoreTests.cs`, then `rtk git commit -m "fix(embeddings): mutate fresh scope state under one file lock"`.

### Task 2: Prove process ownership, migration, cancellation, and measured impact

**Interfaces:**
- Consumes Task 1's unchanged public vector API; parent-owned `TestProcessRunner`/`TestProcessProtocol` contracts above.
- Produces internal `Task<int> VectorCommands.RunAsync(string[] args)` in the probe executable. Command: `vector interleave <absolute-vector-directory>`.
- Produces no product API; independent-process regression exercises the public vector methods.

- [ ] **Step 1: Add the probe command in `VectorCommands.cs`.** Use the parent probe project's namespace and `TestProcessProtocol`; only append the vector branch to its `internal static Task<int> DispatchAsync(string[] args)` implementation:

```csharp
internal static class VectorCommands
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length != 2 || args[0] != "interleave") return 1;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var store = new VectorStore(args[1], "test");
        await store.ReplaceMemoryVectorsAsync("local", "alpha", [(1, new float[] { 1, 0, 0 })], timeout.Token);
        await TestProcessProtocol.WriteEventAsync("ready");
        await TestProcessProtocol.WaitForContinueAsync(timeout.Token);
        await TestProcessProtocol.WriteEventAsync("entered");
        await store.ReplaceMemoryVectorsAsync("local", "alpha", [(1, new float[] { 9, 0, 0 })], timeout.Token);
        await TestProcessProtocol.WriteEventAsync("completed");
        return 0;
    }
}
// Program.DispatchAsync branch, before its unknown-command refusal:
// if (args.Length > 0 && args[0] == "vector") return await VectorCommands.RunAsync(args[1..]);
```

Let the shared dispatcher report exceptions as `error` and exit 1. No sleeps, inherited ambient store, production directory, model, or provider is involved.

- [ ] **Step 2: Add the process regression.** New `VectorMutationOwnershipTests` implements `IDisposable`, creates `_dir = Path.Combine(Path.GetTempPath(), "scrinia-vector-ownership-" + Guid.NewGuid().ToString("N"))` in its constructor and deletes that owned directory after disposing all stores/processes, matching `VectorBatchReplaceTests`' isolation pattern. Import `Scrinia.Core`, `.Embeddings`, `Scrinia.TestDoubles`, `FluentAssertions`, and `Xunit`:

```csharp
[Fact]
public async Task SeparateProcess_PreservesAnUnrelatedWriter()
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var child = await TestProcessRunner.StartAsync(["vector", "interleave", _dir], timeout.Token);
    await child.ReadEventAsync("ready", timeout.Token);
    using (var peer = new VectorStore(_dir, "test"))
        await peer.ReplaceMemoryVectorsAsync("local", "beta", [(1, new float[] { 0, 1, 0 })], timeout.Token);
    await child.SendAsync("continue", timeout.Token);
    await child.ReadEventAsync("entered", timeout.Token);
    await child.ReadEventAsync("completed", timeout.Token);
    (await child.WaitForExitAsync(timeout.Token)).Should().Be(0);
    using var fresh = new VectorStore(_dir, "test");
    fresh.GetVectors("local").Select(v => v.Name).Should().BeEquivalentTo(["alpha", "beta"]);
    fresh.GetVectors("local").Single(v => v.Name == "alpha").Vector.Should().Equal(9f, 0f, 0f);
}
```

Demonstrate that this test fails on the pre-Task-1 source in the isolated baseline, then passes with Task 1. The red failure must be a missing beta vector, not a harness launch failure.

- [ ] **Step 3: Add cancellation and migration regression tests to the same fixture.** These pin the lock-owner extraction rather than its private implementation shape:

```csharp
[Fact]
public async Task CancelledLockWait_ReleasesTheScopeGate()
{
    using var store = new VectorStore(_dir, "test");
    await store.UpsertAsync("local", "alpha", 1, [1f, 0f, 0f]);
    string path = Directory.GetFiles(_dir, "vectors.bin", SearchOption.AllDirectories).Single();
    using (var held = FileLock.AcquireExclusive(path + ".lock"))
    using (var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(150)))
    {
        Func<Task> attempt = () => store.UpsertAsync("local", "beta", 1, [0f, 1f, 0f], cancelled.Token);
        await attempt.Should().ThrowAsync<OperationCanceledException>();
    }
    await store.UpsertAsync("local", "beta", 1, [0f, 1f, 0f]);
    using var fresh = new VectorStore(_dir, "test");
    fresh.GetVectors("local").Select(v => v.Name).Should().BeEquivalentTo(["alpha", "beta"]);
}

[Fact]
public async Task LegacyMigration_AndMutation_PreserveTheExistingVector()
{
    const string scope = "local:foo/bar";
    using (var seed = new VectorStore(_dir, "test"))
        await seed.UpsertAsync(scope, "alpha", 1, [1f, 0f, 0f]);
    string current = Directory.GetFiles(_dir, "vectors.bin", SearchOption.AllDirectories).Single();
    string legacyDirectory = Path.Combine(_dir, "local_foo_bar");
    Directory.CreateDirectory(legacyDirectory);
    File.Move(current, Path.Combine(legacyDirectory, "vectors.bin"));
    using var store = new VectorStore(_dir, "test");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    await store.UpsertAsync(scope, "beta", 1, [0f, 1f, 0f], timeout.Token);
    using var fresh = new VectorStore(_dir, "test");
    fresh.GetVectors(scope).Select(v => v.Name).Should().BeEquivalentTo(["alpha", "beta"]);
    File.Exists(Path.Combine(legacyDirectory, "vectors.bin")).Should().BeFalse();
}
```

Also extend `IndependentInstances_MutateFreshScopeState` with a removal-followed-by-rewrite assertion: after peer B removes alpha and adds beta, A replaces a different name gamma; fresh state must contain beta and gamma, never resurrect alpha. Use the exact public call sequence:

```csharp
await a.ReplaceMemoryVectorsAsync("local", "alpha", Plan(1));
await b.RemoveAsync("local", "alpha");
await b.ReplaceMemoryVectorsAsync("local", "beta", Plan(1));
await a.ReplaceMemoryVectorsAsync("local", "gamma", Plan(1));
using var fresh = new VectorStore(_dir, "test");
fresh.GetVectors("local").Select(v => v.Name).Should().BeEquivalentTo(["beta", "gamma"]);
```

- [ ] **Step 4: Run process and integration gates.** `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~VectorMutationOwnershipTests|FullyQualifiedName~VectorBatchReplaceTests|FullyQualifiedName~VectorStoreTests|FullyQualifiedName~VectorCandidateLookupTests|FullyQualifiedName~CoreEmbeddingEventHandler"`, then `rtk proxy dotnet test tests/Scrinia.Plugin.Embeddings.Tests/Scrinia.Plugin.Embeddings.Tests.csproj --filter "FullyQualifiedName~EmbeddingsPluginIncrementalEmbedTests|FullyQualifiedName~IndexerParityTests|FullyQualifiedName~EmbeddingsToolsTests"`. Expected: PASS. Run the process suite on Windows and the available Unix CI host; record a missing platform as unverified, not passed.

- [ ] **Step 5: Measure the existing lanes once before/after integration.** Coordinate with the parent so baseline and repaired runs use the same isolated machine/tree settings. Run `rtk proxy dotnet run -c Release --project tests/Scrinia.Benchmarks -- --filter "*VectorWriteBenchmarks*" --exporters json` and the existing multi-memory lane `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter FullyQualifiedName~EmbeddingBenchmarkTests.StoreLatency_Comparison --logger "console;verbosity=detailed"`. The latter uses local Model2Vec and may skip when assets are unavailable; report that limitation. Do not equate the empty-store single-memory benchmark with multi-memory coverage. Capture timings and allocations in the parent validation record; performance results do not permit unsafe cached writes.

- [ ] **Step 6: Update current embedding architecture documentation.** Explain that scope mutations reread under an exclusive file lease and atomically replace the complete file; readers in another already-warm instance may retain their old read snapshot until their next mutation/reload, but may never use it to overwrite peers. Derived vectors do not enter the authoritative bundle transaction. This repair is write coherence, not a new read-cache invalidation protocol.

- [ ] **Step 7: Commit.** `rtk git add tests/Scrinia.TestProcess/VectorCommands.cs tests/Scrinia.TestProcess/Program.cs tests/Scrinia.Tests/Embeddings/VectorMutationOwnershipTests.cs tests/Scrinia.Tests/Embeddings/VectorBatchReplaceTests.cs docs/architecture/embeddings.md`, then `rtk git commit -m "test(embeddings): cover process-safe vector mutation"`. Do not stage unrelated documentation or parent harness changes.

The parent plan owns shared harness creation, integrated build/test, and final plan self-review. This subplan does not authorize implementation before the user's plan review and execution-method selection.
