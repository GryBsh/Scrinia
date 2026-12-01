# Workspace Runtime Ownership Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give each CLI command or workspace MCP session an explicit owner for its store, services, background work, and shutdown.

**Architecture:** Core supplies ordinary constructor-injected dependencies and work/session state; the CLI owns composition and disposal using its existing Microsoft.Extensions DI. MCP handlers borrow an explicit services view; existing public ambient/static entry points remain compatibility paths resolved at invocation time.

**Tech Stack:** .NET 10, C#, existing Microsoft.Extensions hosting/DI/logging, MCP SDK, source-generated JSON, xUnit; no new runtime package or queue framework.

**Spec:** `docs/superpowers/specs/2026-12-01-architecture-simplification-design.md`, stage 4. Execute after stages 1–3; shared execution/release gates: `docs/superpowers/plans/2026-12-01-architecture-simplification.md`.

## Global Constraints

- The existing 0.6.0 version remains unchanged. Benchmark work remains paused; no publication or live model requests.
- Preserve NMP/2 and active durable JSON schemas, identifiers, enum strings, filenames, checksums, limits, and recovery authorization.
- Preserve workspace admission and locking order, proven-commit handling, uncertain-outcome evidence, freshness checks, and rollback proof.
- Keep native ML dependencies optional. Do not add hosting or a DI container dependency to Core.
- Keep configuration reload watchers disabled in stdio hosts. Preserve secret transport and the workspace-only shared-enabled setting.
- Keep public static helpers, parameterless MCP construction, old public store/provider constructors, and `CircuitBreakerRegistry` behavior on legacy paths. No implicit circuit-breaker policy change.
- Session budgets and ephemerals span a command/server session. An injected null sink/contributor never consults a process default. Preserve awaited event-sink calls.
- Use separate implementer/reviewer agents per task; review each scoped commit before proceeding. Leave others' changes untouched; shell commands start with `rtk`.

## Review Focus

- Timed-out work that ignores cancellation must retain its store/provider until eventual completion, without reopening the runtime (tasks 1, 3).
- A null injected sink/contributor must not inherit another runtime's defaults, including MCP resources (tasks 2, 4).
- Partial startup failure and aliases to the same disposable must neither leak created resources nor dispose borrowed resources twice (task 3).
- Repeated calls in one session preserve budget/ephemerals; another session remains isolated; legacy objects created before configuration resolve it later (task 2).
- Exceptional command exit and stdio shutdown must flush derived work before releasing dependencies while preserving bounded exit behavior (task 4).

---

### Task 1: Instance-owned background work with terminal completion

**Files:** Create `src/Scrinia.Core/BackgroundWorkGroup.cs`, `tests/Scrinia.Tests/BackgroundWorkGroupTests.cs`; modify `src/Scrinia.Core/BackgroundWork.cs`, `FileMemoryStore.cs`, `StoreFactory.cs`, `Search/EntityFactMaterializer.cs`; retain `tests/Scrinia.Tests/BackgroundWorkTests.cs`, `CliLifecycleFactFlushTests.cs`.

**Interfaces:** All new types are internal Core types; no service provider or CLI reference.
```csharp
sealed class BackgroundWorkGroup {
    void Fire(Func<CancellationToken, Task> work, string description);
    IBackgroundWorkRegistration Register(IBackgroundWorkParticipant participant);
    int InFlightCount { get; }
    Task<bool> DrainAsync(TimeSpan timeout); // reusable, existing semantics
    Task<BackgroundShutdownResult> CompleteAsync(TimeSpan timeout, TimeSpan cancellationGrace);
}
sealed record BackgroundShutdownResult(bool Completed, Task Completion);
// Preserve existing constructors; add the injected internal constructor:
FileMemoryStore(string workspaceRoot, RankerOptions? rankerOptions,
    MemoryValidationOptions? writeValidationOptions,
    IMultiMemoryParticipantAdapterFactory? participantAdapterFactory, BackgroundWorkGroup backgroundWork);
```
`Completion` means terminal quiescence, not just cancellation requested. `BackgroundWork` forwards its unchanged public methods to `internal static BackgroundWorkGroup LegacyGroup`; existing public store constructors use that group. Extend `StoreFactory.Create` with an internal overload accepting the group; the runtime uses it.

- [ ] Add barrier-driven `TwoGroups_DrainDoesNotTouchOtherGroup`, `TerminalTimeout_RetainsWorkAndEventuallyCompletes`, `TerminalCompletion_RejectsLaterAdmission`, and `TerminalDrain_IncludesWorkQueuedByAdmittedWork`. Assertions: `Assert.False(result.Completed); Assert.False(result.Completion.IsCompleted);` while blocked; release work, await completion; no foreign token cancellation; post-completion Fire/Register throws `ObjectDisposedException`.
- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~BackgroundWorkGroupTests"`; expect missing-type failures before implementation.
- [ ] Move the existing scheduler/participant machinery into the group, retaining nonterminal drain finalization/deferred admission and cancellation semantics. Terminal completion never resets into an accepting generation; already admitted work and follow-on work it queues before final quiescence are counted. Retain tokens and captured dependencies while tasks remain active; use an eventual-completion task rather than disposing after timeout. Forward existing test hooks through the legacy group.
- [ ] Inject the group into fact-materializer registration and `FileMemoryStore.InvalidateEntityFacts`; do not change durable writes, flush generation checks, or store disposal policy. Keep the default grace at the caller, not a second CLI timeout constant here.
- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~BackgroundWork|FullyQualifiedName~CliLifecycleFactFlush|FullyQualifiedName~EntityFact"`; expect PASS, including reusable drain-after-timeout tests. Reviewer checks actual quiescence versus a successful wait on cancellation.
- [ ] Scoped commit: `rtk git commit -m "refactor: scope background work to an owned group"`.

### Task 2: Explicit MCP services, operation admission, and session state

**Files:** Create `src/Scrinia.Core/WorkspaceServices.cs`, `WorkspaceOperationGate.cs`, `SessionBudgetState.cs`, `src/Scrinia.Mcp/WorkspaceMemoryResources.cs`, `tests/Scrinia.Tests/WorkspaceServicesTests.cs`; modify `src/Scrinia.Core/SessionBudget.cs`; `src/Scrinia.Mcp/MemoryTools.cs`, `MemoryTools.Core.cs`, `MemoryTools.Agent.cs`, `MemoryTools.Skills.cs`, `MemoryTools.Lifecycle.cs`, `ScriniaMcpResources.cs`. Adapt any legacy-persona filename moved by stage 2 rather than restoring deleted authoring code.

**Interfaces:** Internal Core types; the services record contains fixed, non-owning references, never `IServiceProvider` or dynamic service lookup.
```csharp
sealed record WorkspaceServices(IMemoryStore Store, ISearchScoreContributor? SearchContributor,
    EntityGraphScoreContributor? EntityContributor, IMemoryEventSink? EventSink,
    SearchCandidateOptions CandidateOptions, SessionBudgetState SessionBudget,
    BackgroundWorkGroup BackgroundWork, WorkspaceOperationGate Operations);
sealed class WorkspaceOperationGate {
    WorkspaceOperationLease Enter(CancellationToken cancellationToken);
    Task StopAsync(); // close admission, request cancellation, await all leases
}
sealed class WorkspaceOperationLease : IDisposable { CancellationToken CancellationToken { get; } }
sealed class SessionBudgetState {
    void RecordAccess(string memoryName, long charsLoaded);
    long TotalCharsLoaded { get; }
    int EstimatedTokensLoaded { get; }
    IReadOnlyDictionary<string, (long Chars, int EstTokens)> Breakdown { get; }
}
// In MCP: retain public ScriniaMcpTools(); add internal ScriniaMcpTools(WorkspaceServices services).
// WorkspaceMemoryResources(WorkspaceServices services) exposes instance ReadMemory(string? name, CancellationToken ct).
```
Preserve old static `ScriniaMcpResources.ReadMemory(string?, CancellationToken)` via a shared internal implementation taking `IMemoryStore`; register only the new instance resource handler in production under the unchanged URI. Preserve `SessionBudget.OverrideStore` for legacy tests; its wrappers and instance state use the same accounting algorithm. Gate completion is idempotent; runtime resources are not disposed by a lease.

- [ ] Add `InjectedNulls_DoNotUseDefaults` (`Assert.Equal(0, poisonSink.Calls)` and poison contributor calls), `SameSession_KeepsBudgetAndEphemerals` (two recalls accumulate, remembered `~scratch` survives), `IndependentSessions_DoNotShareMutableState` (other budget zero and ephemeral absent), `LegacyConstruction_ResolvesAtInvocation` (construct parameterless tools before setting Current, then operation uses the new store), and `GateStop_RejectsNewCallsButWaitsForActiveLease`.
- [ ] Add `InjectedResource_ReadsItsStoreDespitePoisonDefault` and compare its output/errors with the existing static resource API; preserve resource URI, missing-memory error, tool names and parameter schemas. Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~WorkspaceServicesTests"`; expect missing APIs to fail.
- [ ] Resolve injected services at operation entry; enter a lease for each top-level tool/resource call and use its token. Legacy paths read the existing contexts at invocation time. Convert only helpers needing runtime data to instance helpers; pure helpers remain static. Pass candidate options explicitly to `SearchPipeline.ExecuteAsync`; retain its old overload/fallback. Do not fall through when an injected nullable service is null.
- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~WorkspaceServicesTests|FullyQualifiedName~SessionBudget|FullyQualifiedName~EphemeralLifecycle|FullyQualifiedName~Mcp|FullyQualifiedName~SearchCandidate"`; expect PASS. Reviewer checks nested handler calls release all leases and no new public helper accidentally becomes an MCP tool.
- [ ] Scoped commit: `rtk git commit -m "refactor: inject workspace services into MCP handlers"`.

### Task 3: Own workspace startup, plugins, and terminal shutdown

**Files:** Create `src/Scrinia/Services/WorkspaceRuntime.cs`, `WorkspaceRuntimeFactory.cs`, `EmbeddingSession.cs`, `tests/Scrinia.Tests/WorkspaceRuntimeTests.cs`; modify `src/Scrinia/Commands/EmbeddingsHost.cs`, `MaintenanceSchedulerHost.cs`, `src/Scrinia/Services/MaintenanceScheduler.cs`, `McpPluginHost.cs`, `src/Scrinia.Core/Embeddings/EmbeddingProviderFactory.cs`; extend `EmbeddingsHostTests.cs`, `McpPluginHostTests.cs`, `MaintenanceSchedulerTests.cs` under `tests/Scrinia.Tests/`.

**Interfaces:** Internal CLI types, consuming Core task 1–2 types and stage 1's `EmbeddingOptionsReader.Read(Func<string,string?>)` returning `EmbeddingOptionsReadResult`. Full option keys are resolved once per initialization; diagnostics expose key/code/type only.
```csharp
sealed record RuntimeDependency<T>(T Value, bool TransferOwnership = false);
sealed record WorkspaceRuntimeOptions(bool EnableEmbeddings = true, bool EnableMaintenance = false);
sealed record WorkspaceRuntimeOverrides(RuntimeDependency<IMemoryStore>? Store = null,
    RuntimeDependency<IEmbeddingProvider>? Provider = null, RuntimeDependency<ILoggerFactory>? LoggerFactory = null,
    RuntimeDependency<ISearchScoreContributor?>? SearchContributor = null,
    RuntimeDependency<IMemoryEventSink?>? EventSink = null);
sealed record RuntimeShutdownResult(bool Completed, Task Completion);
sealed class WorkspaceRuntime : IAsyncDisposable {
    string Root { get; } WorkspaceServices Services { get; }
    string? GetConfigValue(string key, string? defaultValue = null);
    Task InitializeEmbeddingsAsync(CancellationToken ct = default);
    Task<EmbeddingReindexer.Result?> ForceReindexAsync(CancellationToken ct = default);
    Task<RuntimeShutdownResult> ShutdownAsync(TimeSpan drainTimeout, TimeSpan cancellationGrace);
    ValueTask DisposeAsync(); // same terminal shutdown: 10s drain, 2s grace; idempotent
}
static class WorkspaceRuntimeFactory {
    Task<WorkspaceRuntime> OpenAsync(string? workspaceRoot, WorkspaceRuntimeOptions options,
        WorkspaceRuntimeOverrides? overrides = null, CancellationToken ct = default);
}
```
`EmbeddingSession : IAsyncDisposable` owns factory-created/transferred resources; its `ISearchScoreContributor? SearchContributor`, `IMemoryEventSink? EventSink`, and `EntityGraphScoreContributor? EntityContributor` are borrowed references to consumers. Define `static Task<EmbeddingSession> CreateAsync(string root, IMemoryStore store, Func<string,string?> resolve, WorkspaceRuntimeOverrides? overrides, CancellationToken ct)` and `Task<EmbeddingReindexer.Result?> ForceReindexAsync(IMemoryStore store, CancellationToken ct)`; the runtime forwards reindex calls. Core gains `internal static IEmbeddingProvider EmbeddingProviderFactory.CreateUnregistered(EmbeddingOptions options, string modelsDir, ILogger logger)`; public `Create` retains registration behavior. Add `MaintenanceScheduler(FileMemoryStore store, IWorkspaceConfig config, BackgroundWorkGroup backgroundWork, MaintenanceInvokeAsync? invoke = null)` alongside its old constructor; this path uses the supplied group.

- [ ] Add `BorrowedDependencies_AreNotDisposed`, `TransferredAlias_IsDisposedExactlyOnce`, `StartupFailure_DisposesOnlyCreatedResources`, `InitializeTwice_CreatesOnePipeline`, `CapturedRoot_DoesNotFollowWorkspaceSetup`, and `UnregisteredProvider_DoesNotOverwriteLegacyRegistry`. Assert dispose counts `0/1`, one pipeline initialization, correct root-specific setting, and `Assert.Same(originalBreaker, registeredBreaker)` after a new runtime is opened. Add `BorrowedStoreRootMismatch_RejectsBeforeInitialization`: using existing workspace identity rules, a supplied store for another root yields `ArgumentException`, no provider initialization or writes, and zero disposal of the borrowed store.
- [ ] Add `ShutdownTimeout_RetainsDependenciesUntilCompletion`: block a foreground lease/background job ignoring cancellation; assert incomplete result, zero disposal, rejected new calls; release it, await `result.Completion`, assert owned disposal once. `Shutdown_StopsMaintenanceThenDrainsThenDisposes` records and asserts that order. Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~WorkspaceRuntimeTests"`; expect missing APIs to fail.
- [ ] Compose resources in locals, transfer to the runtime only after successful initialization, and dispose failed partial construction. Default override fields mean factory discovery; a supplied `RuntimeDependency<T?>` containing null means explicitly absent. Created resources are owned, injected resources borrowed unless transferred; deduplicate disposal by reference identity. Do not make rerankers/sinks dispose their borrowed provider.
- [ ] Capture resolved root in config lookup and preserve precedence/shared-enabled behavior. Move provider/plugin discovery and reindexing into `EmbeddingSession`; keep legacy `EmbeddingsHost` wrappers until task 4 migrates callers. `OpenAsync` returns a fully initialized services view; initialization is idempotent for its fixed options, and disabled embeddings remain disabled. Configuration/model preparation must finish before opening the runtime, so previously injected handlers never retain a superseded services view. Preserve lexical fallback and plugin restart/negotiation behavior. Remove per-load ProcessExit handlers on the new path; use one best-effort owner fallback with no claim of a successful drain.
- [ ] Implement one terminal completion pipeline: close/cancel foreground gate and settle leases; stop/cancel/await maintenance; complete background work; then dispose owned provider/plugin, store, and logger factory. Return incomplete on deadline/grace expiry while that pipeline retains all referenced resources and later completes cleanup; never reopen or dispose beneath active users. `Completion` covers eventual cleanup, and repeated shutdown returns the same completion task. Preserve the normal 10-second drain and 2-second cancellation grace; do not turn `DisposeAsync` into an unbounded wait after an incomplete result.
- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~WorkspaceRuntimeTests|FullyQualifiedName~EmbeddingsHostTests|FullyQualifiedName~McpPluginHost|FullyQualifiedName~MaintenanceScheduler|FullyQualifiedName~ResilientEmbeddingProvider"`; expect PASS. Reviewer checks legacy registry side effects and timeout resource retention explicitly.
- [ ] Scoped commit: `rtk git commit -m "refactor: own workspace runtime startup and shutdown"`.

### Task 4: Move production CLI/stdio paths onto owned runtimes

**Files:** Modify `src/Scrinia/Program.cs`; `src/Scrinia/Commands/WorkspaceSetup.cs`, `EmbeddingsHost.cs`, `MaintenanceSchedulerHost.cs`, `ScriniaCommands.cs`, `ScriniaCommands.Serve.cs`, `ScriniaCommands.Memory.cs`, `ScriniaCommands.Facts.cs`, `ScriniaCommands.Bundle.cs`, `ScriniaCommands.Maintenance.cs`, `ScriniaCommands.HintCommand.cs`, `ScriniaCommands.Setup.cs`, `ScriniaCommands.Migration.cs`, `ScriniaCommands.Hooks.cs`, `SharedBaseCommands.cs`, `SharedEnableCommands.cs`, `TrackingCommands.cs`. Preserve `ScriniaCommands.SharedServe.cs` existing ownership. Add `tests/Scrinia.Tests/WorkspaceRuntimeIntegrationTests.cs`; update `CliLifecycleFactFlushTests.cs`, `MaintenanceSchedulerHostTests.cs`, `EmbeddingsHostTests.cs`, `docs/architecture/cli.md`, `docs/architecture/core.md`, `AGENTS.md`.

**Interfaces:** Consume task 3 factory/runtime; existing command signatures stay unchanged. New internal overloads of setup/hook helpers accept `WorkspaceRuntime` where needed; no helper obtains a runtime via service lookup. `serve` registers the borrowed services and injected MCP tool/resource instances with existing Microsoft.Extensions DI; the command owns and disposes the runtime outside the host.

- [ ] Add `TwoConcurrentRuntimes_UseOwnStoresOptionsSinksAndBudgets`, `ProductionCommands_LeaveLegacyDefaultsUnchanged`, `ShortCommand_FlushesBeforeOwnedStoreDisposal`, `ExceptionalCommand_StillClosesRuntime`, and `StdioStop_PreservesResourceUriAndPluginLifetime`. Use poisoned legacy defaults, fake embedding/plugin callers, barriers, and temporary workspaces; assert both sinks receive only their workspace, unchanged static defaults/registry, expected accumulated budgets, and disposal ordering. Extend existing CLI process fixtures instead of introducing another helper process.
- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~WorkspaceRuntimeIntegrationTests|FullyQualifiedName~CliLifecycleFactFlush"`; expect production-default assertions to fail before migration.
- [ ] Open one runtime per command/session, using embeddings/maintenance flags matching current behavior. First-run/setup/config commands perform required model/config preparation using a resolved root and root-captured resolver before `OpenAsync`; subsequent helpers receive the runtime explicitly. Pass runtime services to tools and searches. Do not hold a foreground lease around the entire stdio server; tool/resource calls own their individual leases. Keep explicit lifetime scopes so command leases finish before terminal shutdown, including exceptions.
- [ ] Replace Program's production global drain with each command's owned shutdown result and the existing stderr warning on incomplete completion; command bodies must execute cleanup in `finally`. Preserve command exit codes. Stop stdio transport/handlers before runtime disposal; keep reload watchers disabled. Do not register the disposable owner as a second independently disposed service. Keep legacy static adapters operational but remove all production callers that install workspace-specific defaults or select plugins from static fields.
- [ ] Run the integration filter plus `rtk proxy dotnet test Scrinia.sln` and `rtk proxy dotnet build Scrinia.sln -c Release`; expect zero failures. Inspect every production call to `WorkspaceSetup.Configure`, legacy plugin/scheduler loaders, and assignments to `MemoryStoreContext.Default`, contributor/sink/entity defaults, `SearchCandidateOptions.Default`: none remains outside compatibility implementation. Confirm direct CLI searches/resources also use injected options/store, and metadata tools add no public methods to the tool schema.
- [ ] Reviewer checks all supported CLI forms, legacy adapter tests, shared-server non-regression, ephemeral/session lifetime, and no Core-to-CLI/DI dependency. Update living docs to describe both explicit production ownership and legacy compatibility; run index-defined release/native gates on the combined candidate, without benchmarks or publication.
- [ ] Scoped commit: `rtk git commit -m "refactor: use owned runtimes for CLI and MCP sessions"`.
