# Embedding Configuration Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make every supported embedding option effective through one shared reader without changing configuration precedence, secret transport, or durable writes.

**Architecture:** Core owns a BCL-only reader over a resolved-value delegate. CLI and both plugin entry points adapt their existing sources; the subprocess allowlist remains a separate security contract. No generated binder or new production package is needed.

**Tech Stack:** .NET 10, C#, xUnit/FluentAssertions, existing configuration abstractions and local HTTP test fixtures.

**Spec:** `docs/superpowers/specs/2026-12-01-architecture-simplification-design.md`, Stage 1.

## Global Constraints

- The existing 0.6.0 version remains unchanged. Benchmark work remains paused; nothing is published.
- Preserve `single_underscore > double__underscore > workspace > defaults`; an explicitly empty higher-priority value does not fall through.
- Keep native ML dependencies optional. Do not add hosting or a DI container dependency to Core.
- Keep configuration reload watchers disabled in stdio hosts. Preserve secret transport and the workspace-only shared-enabled setting.
- Preserve configuration locks, recovery admission, and durable replacement; this plan changes reads only.
- Use a separate implementer and reviewer per task in a clean execution worktree from the agreed baseline. Preserve unrelated edits; never stage pre-existing dirty hunks. Prefix shell commands with `rtk`; commit only named changed files.

## Review Focus

1. New option added later: descriptor coverage must fail rather than silently ignore it (Task 1).
2. Empty or malformed higher-priority values: defaults apply per field, never lower-precedence secrets or whole-section fallback (Tasks 1–2).
3. Culture changes and extreme integer values: deterministic parsing and bounded effective retry settings (Task 1).
4. Diagnostics containing credential-looking input or normalization values: emit keys/types/reasons only (Tasks 1–2).
5. Vulkan subprocess supplied extra HTTP configuration: denied keys stay unread and unforwarded (Task 2).

---

### Task 1: Canonical reader and safe diagnostics

**Files:** Create `src/Scrinia.Core/Embeddings/EmbeddingOptionsReader.cs`, `src/Scrinia.Core/Embeddings/EmbeddingConfigurationDiagnostic.cs`, and `tests/Scrinia.Tests/Embeddings/EmbeddingOptionsReaderTests.cs`. Consume existing `EmbeddingOptions.cs` and `Resilience/RetryPolicy.cs`; do not duplicate their defaults/bounds.

**Interfaces:** Internal `EmbeddingOptionsReader.Read(Func<string, string?> resolve) -> EmbeddingOptionsReadResult`; the delegate receives full keys, e.g. `Scrinia:Embeddings:AzureApiKey`, never property-only names. Internal records: `EmbeddingOptionsReadResult(EmbeddingOptions Options, IReadOnlyList<EmbeddingConfigurationDiagnostic> Diagnostics)` and `EmbeddingConfigurationDiagnostic(string Key, EmbeddingConfigurationDiagnosticCode Code, EmbeddingConfigurationValueKind ExpectedType)`. Codes: `InvalidFormat`, `OutOfRange`, `Normalized`; kinds: `String`, `Integer`, `Number`, `Boolean`. Expose internal read-only `SupportedPropertyNames` derived from the descriptor table for coverage tests.

- [ ] Write `Reader_CoversEveryWritablePropertyExactlyOnce`: compare `SupportedPropertyNames` with test-only reflection over writable instance properties; configure distinct nondefault values for all 27 current properties and assert every resulting property. Assert each full key is resolved exactly once and unknown keys are never requested.
- [ ] Write `MalformedField_PreservesValidSiblings`: `SemanticWeight="secret-canary"`, `ChunkSize="400"`, `ChunkOverlap="40"` gives the default weight, 400/40, and one `InvalidFormat/Number` diagnostic. Null values preserve defaults; empty string-valued fields remain empty; empty/malformed Boolean/integer fields keep only their own defaults.
- [ ] Add theories: `fr-FR` and `en-US` both parse weight `12.5` invariantly with `NumberStyles.Float`; `1,5` is invalid in both. Do not add new finite/range restrictions to weight. Chunk size/cap <=0 and overlap <0 use defaults; overlap >=size resets both defaults; cap >=1000 becomes999. Retry input (-1,0) becomes (0,1), (11,10001) becomes (10,10000), matching `new RetryOptions(...)`. Invalid breaker threshold <=0, cooldown <0, or Google dimensions <0 defaults only that field; cooldown/dimensions0 remain0. Numeric overflow defaults its field.
- [ ] Run `rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter FullyQualifiedName~EmbeddingOptionsReaderTests`; expect missing-reader failures before implementation.
- [ ] Implement the descriptor table with `nameof` property identities, typed assignments, and invariant BCL parsing. Snapshot each resolved value once before conversion; start with `new EmbeddingOptions()`. Use `RetryOptions` to obtain retry clamps and existing `NormalizeGuardrails()` for chunk corrections. Translate corrections into structured diagnostics by field; never expose its raw value-bearing messages or exception text. Keep provider-specific required-credential checks in the provider construction path.
- [ ] Assert diagnostics' serialized/displayed representations never contain canaries, supplied numbers, credentials, or a whole options object; keys, codes, and expected types suffice. Run the focused command again; expect all PASS.
- [ ] Obtain the independent task review, then `rtk git add -- src/Scrinia.Core/Embeddings/EmbeddingOptionsReader.cs src/Scrinia.Core/Embeddings/EmbeddingConfigurationDiagnostic.cs tests/Scrinia.Tests/Embeddings/EmbeddingOptionsReaderTests.cs` and `rtk git commit -m "fix: centralize embedding option conversion"`.

### Task 2: Integrate all sources and prove the CLI path

**Files:** Modify `src/Scrinia/Commands/EmbeddingsHost.cs`, `src/Scrinia.Core/Embeddings/PluginConfigProtocol.cs`, `src/Scrinia.Plugin.Embeddings/EmbeddingsPlugin.cs`, `src/Scrinia.Plugin.Embeddings.Cli/Program.cs`, `tests/Scrinia.Tests/ConfigEnvVarConventionTests.cs`, `tests/Scrinia.Tests/Embeddings/PluginChunkConfigTransportTests.cs`, `tests/Scrinia.Tests/PluginSecretTransportTests.cs`, and `tests/Scrinia.Plugin.Embeddings.Tests/EmbeddingsPluginConfigBindingTests.cs`. Create `tests/Scrinia.Tests/Embeddings/EmbeddingConfigurationIntegrationTests.cs`. Update `docs/cli-reference.md` and `docs/architecture/embeddings.md` for actual fallback/bounds.

**Interfaces:** Consume Task 1's reader/result. Retain `PluginConfigProtocol.BuildOptions(Func<string,string?> getConfig, Action<string>? warn = null)` as a public forwarding compatibility wrapper that masks all keys outside `Keys` before invoking the reader. Keep `EmbeddingsPlugin.Configure(IConfiguration configuration)`. Make existing `EmbeddingsHost.BuildEmbeddingOptions() -> EmbeddingOptions` internal and reduce it to reader invocation plus value-free diagnostics, so tests exercise the production configuration adapter.

- [ ] Write CLI integration tests: in an isolated workspace, populate Azure endpoint/key/deployment/version/UseV1 and Google key/model/base URL/dimensions; call the host adapter, then `EmbeddingProviderFactory.Create`; assert concrete Azure/Google provider types and every configured option. Constructors need no network. A loopback-only OpenAI-compatible endpoint returning503 verifies `MaxRetries=0` makes one attempt and `MaxRetries=2` makes three; use an isolated store and dispose providers.
- [ ] Extend the existing environment-isolated collection: single form beats double and workspace, double beats workspace, missing values use defaults, and the resolver returns `""` without falling through. Test explicit empty input directly if the OS environment API deletes empty variables. Keep `NoSharedEnabledEnvTests` and configuration durability tests unchanged and passing.
- [ ] Add plugin parity assertions: malformed weight plus valid400/40 chunk settings retains400/40 in both paths; invalid overlap and chunk caps normalize identically. Feed the compatibility wrapper a resolver that throws on nonallowlisted keys and assert no throw. Secret canaries must remain absent from argv and diagnostics; unknown/Azure/Google/Voyage keys are not newly forwarded.
- [ ] Run `rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~EmbeddingConfigurationIntegrationTests|FullyQualifiedName~ConfigEnvVarConventionTests|FullyQualifiedName~PluginChunkConfigTransportTests|FullyQualifiedName~PluginSecretTransportTests"` and `rtk dotnet test tests/Scrinia.Plugin.Embeddings.Tests/Scrinia.Plugin.Embeddings.Tests.csproj --filter FullyQualifiedName~EmbeddingsPluginConfigBindingTests`; expect the new assertions to fail against current wiring.
- [ ] Replace host conversion with `Read(WorkspaceSetup.GetConfigValue)`; plugin library uses `Read(key => configuration[key])` on the root configuration, not its already-prefixed section. Replace whole-section catch/default logic and partial normalization. Plugin executable keeps the allowlisted forwarding wrapper. Render only diagnostic key/code/expected type on stderr. Do not broaden provider selection or alter the two Vulkan initialization paths.
- [ ] Run both focused commands plus `rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~NoSharedEnabledEnvTests|FullyQualifiedName~ConfigCommandDurabilityTests|FullyQualifiedName~AtomicConfigWriteTests|FullyQualifiedName~EmbeddingOptionsGuardrailTests"`; expect all PASS. Review no-watch host arguments and transport whitelist diff. Defer removing Binder's package reference unless a separate consumer/dependency check proves it unused.
- [ ] Obtain independent review; stage only this task's changes with `rtk git add -- src/Scrinia/Commands/EmbeddingsHost.cs src/Scrinia.Core/Embeddings/PluginConfigProtocol.cs src/Scrinia.Plugin.Embeddings/EmbeddingsPlugin.cs src/Scrinia.Plugin.Embeddings.Cli/Program.cs tests/Scrinia.Tests/ConfigEnvVarConventionTests.cs tests/Scrinia.Tests/Embeddings/PluginChunkConfigTransportTests.cs tests/Scrinia.Tests/PluginSecretTransportTests.cs tests/Scrinia.Plugin.Embeddings.Tests/EmbeddingsPluginConfigBindingTests.cs tests/Scrinia.Tests/Embeddings/EmbeddingConfigurationIntegrationTests.cs docs/cli-reference.md docs/architecture/embeddings.md` and `rtk git commit -m "fix: honor embedding configuration across host boundaries"`. The orchestrator runs the normal solution and maintained native release gates for the combined candidate; this task does not publish or restart benchmarks.
