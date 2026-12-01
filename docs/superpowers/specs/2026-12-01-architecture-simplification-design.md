# Scrinia architecture simplification design

Date: 2026-12-01
Status: Draft for design approval
Baseline: current checkout based on `3f04b2f7d2a5e10afeee82bd91f7f3d10a17d715`

## Intent and agreed direction

Reduce Scrinia's maintenance burden and make its components understandable by their present responsibilities. Stored assistant personas overlap with harness-managed instructions and skills. Historical implementation phases should not determine component names. Established libraries should replace custom infrastructure when they remove responsibility without adding disproportionate dependencies or changing important behavior.

The user agreed to the review's phased direction: configuration correctness, persona retirement, deletion and naming cleanup, explicit runtime ownership, then selective library evaluation. That agreement chooses the direction and order; this document specifies the implementation contract for approval. Benchmark work remains paused. Nothing in this design authorizes publication or a benchmark restart.

This is a multi-stage project. Stages must remain independently reviewable; they do not need one large refactor or a new project graph. The existing 0.6.0 version remains unchanged. The configuration defect is release-relevant; approving this design does not automatically turn every later cleanup or library experiment into a release gate.

## Approaches

| Approach | Benefit | Cost and disposition |
| --- | --- | --- |
| Cosmetic cleanup and reduced persona prompting | Smallest patch; improves naming and automatic context. | Leaves redundant authoring, configuration drift, and ambient runtime ownership. Insufficient for the user's maintenance goal. |
| Phased simplification with durable compatibility | Removes overlapping product behavior and dead abstractions, then consolidates ownership. Standard infrastructure is adopted where it reduces maintenance. | Requires a bounded legacy-persona compatibility path and staged testing. **Selected direction**, following the user's agreement to the review. |
| Broad framework replacement and immediate persona removal | Potentially deletes the most code at once. | Changes unrelated semantics, increases dependency/migration scope, and risks old stores and backups. Rejected. |

For personas specifically, retaining authoring indefinitely would keep most of the unwanted feature. Removing all readers and codecs immediately would make existing data and old recovery evidence unusable without another tool. Retire normal authoring and prompting now, while preserving data access and recovery.

## Goals, constraints, and exclusions

Goals:

- Every supported embedding setting reaches the runtime consistently.
- Users no longer create or automatically load Scrinia-managed assistant personas.
- Existing persona data, metadata, backups, and interrupted transactions remain accessible or recoverable.
- Active component names describe their roles; unused result abstractions disappear.
- Production host lifetimes have explicit owners and dependencies.
- New packages earn their place by removing custom responsibility.

Constraints:

- Preserve NMP/2 and active durable JSON schemas, identifiers, enum strings, filenames, checksums, limits, and recovery authorization.
- Preserve workspace admission and locking order, proven-commit handling, uncertain-outcome evidence, freshness checks, and rollback proof.
- Keep the ten workspace and ten shared MCP tool families and their names. Preserve existing command forms and ordinary-memory/skill behavior except where persona retirement is explicitly specified.
- Keep native ML dependencies optional. Do not add hosting or a DI container dependency to Core.
- Keep configuration reload watchers disabled in stdio hosts. Preserve secret transport and the workspace-only shared-enabled setting.
- Leave existing unrelated working-tree changes alone. Legacy static entry points needed by current consumers, including paused benchmark code, remain usable during runtime migration.

Exclusions: new storage engines, a general entity/plugin framework, automatic persona-to-skill conversion, a remote server/UI, a major assembly split, changes to benchmark methodology, and adopting a new circuit-breaker policy implicitly.

## Stage 1: one embedding configuration contract

### Ownership and dependency choice

Introduce one lightweight `EmbeddingOptionsReader` beside `EmbeddingOptions` in Core. It accepts a resolved-value function and produces the complete options object plus structured diagnostics. It uses BCL conversion facilities and a single descriptor table for supported fields, typed assignment, defaults, and validation. It does not read environment variables or files itself.

The CLI supplies its existing precedence-aware resolver. The plugin library supplies its `IConfiguration` section lookup. The plugin executable supplies a resolver restricted to `PluginConfigProtocol.Keys`. Remove the CLI's handwritten partial mapper, the subprocess's separate option converter, and the plugin library's whole-section binding/fallback implementation. Keep the subprocess transport allowlist and secret handling separate from the options schema.

**Builder decision:** the review initially proposed generated Microsoft.Extensions binding. Investigation found that whole-section binding does not preserve the current field-by-field malformed-value fallback. Generated wrappers at every host would retain the mapping and add another layer. One BCL-only reader is the smaller implementation for this particular contract. It deliberately retains one descriptor mapping alongside the POCO; a completeness test prevents silent omissions. Existing Microsoft.Extensions DI remains the choice for host composition, and simpler all-or-fail configuration sections may still use generated binding.

The public `EmbeddingOptions` type and property names remain. Defaults come from that type; the reader must not maintain a second set of numeric/string default literals. The descriptor table covers every writable property exactly once, including all Azure, Google, and resilience fields. Test-only reflection may enforce coverage; production does not require reflection or new code generation.

### Resolution and malformed values

Preserve CLI precedence: single-underscore environment variable, double-underscore environment variable, workspace value, then option default. An explicitly empty high-precedence value does not fall through. `Scrinia:Shared:Enabled` remains workspace-only and outside this reader. Read the resolved values for one initialization consistently; this refactor does not introduce watchers or modify configuration-write transactions.

| Input | Required result |
| --- | --- |
| Missing/null | Preserve that property's default. |
| Empty string property | Preserve the explicit empty string. |
| Malformed/empty numeric or Boolean | Keep only that property's default, retain valid siblings, emit a diagnostic naming the key and expected type. |
| Semantic weight | Preserve invariant `NumberStyles.Float` parsing. Additional finite/range restrictions are outside this change. |
| Nonpositive chunk size/cap, negative overlap | Preserve current CLI default fallback. |
| Overlap at or above chunk size, cap at or above stride | Apply existing shared normalization and diagnostics. |
| Retry count/base delay | After parsing, preserve the existing `RetryOptions` bounds: count 0–10, base delay 1–10,000 ms. Report adjustments without raw values. |
| Breaker threshold/cooldown, Google dimensions | Newly wired settings: require threshold > 0 and cooldown/dimensions >= 0; otherwise default that field and report it. Zero dimensions retains provider-default behavior. |
| Unsupported/empty provider or invalid required credentials | Preserve explicit selection and graceful unavailability with lexical fallback; never silently choose a different provider. |
| Unknown keys | Ignore them; do not broaden subprocess access. |

Diagnostics contain keys and reasons, never supplied values, credentials, or entire configuration objects. Provider validation continues to use the provider's own required settings. Apply the same shared chunk guardrails to all supported creation paths. Do not forward HTTP credentials to the Vulkan child just to make every path accept every setting.

Acceptance: fake-provider/HTTP tests exercise resolved configuration through options and provider creation for Azure and Google; all properties roundtrip through the canonical reader; precedence, empty values, malformed siblings, culture, chunk normalization, retry settings, and secret-free diagnostics are covered. No live model or paid API is required.

## Stage 2: retire stored personas, preserve legacy data

### Product behavior

Harness instruction files own assistant behavior. Skills hold reusable process or specialist guidance. Ordinary memory holds user facts and project knowledge. Keep AGENTS.md generation, harness hooks/configuration, and all skill behavior.

`/agent/` remains a reserved retired namespace. It must not become an ordinary memory topic after authoring is removed. Centralize its operation policy in Core so local and shared boundaries cannot drift. Durable-format classification remains distinct from current authoring permissions.

| Surface | Required behavior |
| --- | --- |
| Guide and restore | Remove automatic persona follow-ups and persona-authoring examples. Keep patterns, sessions, checkpoints, and skills. |
| Remember/store/append/replace | Reject persona destinations before creating directories, modifying metadata, or dispatching event sinks. |
| Link | Reject if either endpoint is a persona; neither endpoint may be partially changed. |
| Copy and single-memory import/export/compact | Keep existing reserved-path restrictions. Do not add an alternative route for creating personas. |
| Explicit recall, persona inventory, targeted search | Retain supported access to legacy persona data; identify it as retired data, not instructions to adopt. Inventory must include both Markdown and legacy NMP representations. |
| Explicit forget | Retain intentional deletion using the applicable existing transaction path. Ambiguous overlapping representations must not be silently deleted as a group. |
| Full bundle export/import and recovery | Preserve old agent members, metadata, and validated recovery behavior. These are explicit compatibility exceptions to normal authoring rejection. |

Use the existing `RESERVED_PATH_OPERATION_FORBIDDEN` family for retired authoring, with a specific message: "Stored-agent authoring is retired. Put assistant instructions in your harness configuration, reusable procedures in /skill/, and facts in ordinary memory paths." Preserve normal syntax, privacy, and retained-recovery error precedence. Shared error presentation must not disclose disabled bases or paths the caller cannot access.

Retirement policy applies to supported local/shared operations and their actual mutation entry points, not just advertised MCP descriptions. Table-driven conformance tests cover both link orientations, path aliases, and applicable case handling. A low-level restoration path must not become a general authoring bypass; it continues to require the existing validated bundle/journal workflow.

### Legacy access and collision rules

- Read Markdown in place. If it is absent, decode legacy NMP directly; do not publish Markdown, promote, remove the old index entry, or delete the source artifact as a side effect of recall.
- Remove the tracking-migration persona promotion sweep. Tracking migration may still perform its unrelated tracking responsibilities.
- If a same-name Markdown persona and legacy NMP persona coexist, retain existing Markdown-first recall precedence and add a warning identifying the additional legacy representation. Inventory reports both representations and the collision. Do not merge, replace, or delete either automatically.
- Explicit forget handles a single unambiguous representation. On a collision, refuse with an actionable conflict result and backup/manual-resolution guidance rather than guessing which data should disappear. Case-only collisions receive the same conservative treatment according to the actual filesystem.
- Missing or malformed metadata retains current validation/recovery protections; retirement is not permission to serve unverified content when existing rules refuse it.
- Preserve body files, sidecars, history directories, legacy artifacts, and recovery evidence in place. No bulk data rewrite or automatic conversion is part of installation or first access.

Full bundle compatibility is retained under existing import/overwrite rules. Current bundle export excludes `versions/`, so documentation must distinguish bundle export from a complete filesystem backup of history. No claim of a complete historical backup may rely on the bundle alone.

### Removal and guidance

Delete persona-authoring implementations once all supported mutation paths reject them. Remove the redundant inline agent writer in ordinary `Remember` and the unused embedded-agent loader. Keep the codecs, file-entity transactions, admission checks, and path mappings still used by access, deletion, bundles, or recovery. Compatibility code should be named and organized by its purpose, without a new abstraction framework.

Update the embedded guide, CLI help/reference, setup scaffolds where applicable, contributor guidance, public examples, and tool descriptions together. Keep a short legacy-persona migration/access note. Historical plans and review reports remain historical documents.

Acceptance: authoring fails without mutation on both surfaces; ordinary memories/skills still work; recall of legacy NMP leaves bytes and index unchanged; inventory/collision/forget behavior is explicit; old full bundles roundtrip; interrupted persona transactions and retained bundle journals recover under unchanged validation. Fixtures retain unknown sidecar metadata and history. No actual user persona content is migrated during tests.

## Stage 3: delete scaffolding and name active responsibilities

Remove `B0Result`, wrappers, exception, outcome/failure vocabulary, unused `RecoveryMember`, and their unused MCP JSON roots. Both real consumers inspect `WholeMemoryResult` directly. Preserve warning/recovery response envelopes and actual subsystem outcomes. Delete tests solely of removed mappings; retain tests of real operations, durable outcomes, and golden envelopes.

Rename active internal components:

| Current | New role name |
| --- | --- |
| `B0FaultSeam` | `PersistenceFaultInjector` |
| B2 recovery projection and adapter/interface | `RecoveryMaintenanceProjection`, `RecoveryMaintenanceAdapter`, `IRecoveryMaintenanceAdapter` |
| B3 coordinator projection and adapter/interface | `TransactionMaintenanceProjection`, `TransactionMaintenanceAdapter`, `ITransactionMaintenanceAdapter` |
| B4 participant projection and adapter/interface | `ParticipantMaintenanceProjection`, `ParticipantMaintenanceAdapter`, `IParticipantMaintenanceAdapter` |
| B4 rejected/quarantine projections | `RejectedParticipantMaintenanceProjection`, `ParticipantQuarantineProjection` |
| `B4Validation` | `TransactionalParticipantValidation` |
| B4 recovery state / rehydration request | `TransactionalParticipantRecoveryState`, `TransactionalParticipantRehydrationRequest` |
| `B4ParticipantRequestMetadata` | `RejectedParticipantRequestMetadata` |

Rename related internal result-group variables and tests by the contracts they protect. Preserve all durable property names, explicit enum converters, versions, and file identities. Move the fault dispatcher/state used by `DurableFile` out of `FileMemoryStore` into the role-named fault injector. Preserve the documented mutable/immutable AsyncLocal scheduling distinctions.

**Builder decision on public compatibility:** internal dead types can be deleted now. The public `CircuitBreakerRegistry` and public static runtime entry points receive a compatibility treatment rather than an unannounced source/binary API removal. Mark the registry as legacy in documentation; keep its existing public behavior on legacy construction paths. New explicitly owned runtime construction does not require a global registry. Its eventual public removal is separate release work. Do not add a new registry framework to replace it.

Acceptance: representative old transaction/journal fixtures still deserialize and recover; golden envelopes remain unchanged; actual fault-boundary tests still inject at the same points. No active type name carries a B0/B2/B3/B4 phase prefix after the cleanup.

## Stage 4: explicit runtime ownership

### Runtime boundary

Create one owned runtime per CLI command or workspace MCP server session. It owns the configured store and runtime resources it creates: providers, plugin process/host, search contributors, event sinks, and scheduled background work. Runtime services passed to operations are non-owning references; an operation must not dispose them. A runtime factory accepts caller-owned services for tests/embedding without assuming ownership unless explicitly transferred.

The CLI composition root uses existing Microsoft.Extensions DI. Core accepts dependencies through constructors or explicit arguments and does not resolve a service provider. Keep current project boundaries. The shared server's existing constructor-based ownership is a local model, not a reason to rebuild it.

The production MCP tool instance receives dependencies explicitly; tool names, schemas, and envelopes stay stable. Production resource handlers receive the same runtime while preserving resource URIs. Public static resource/tool helpers and parameterless construction remain compatibility adapters for existing callers; they do not dictate new production ownership. Compatibility bridges resolve at invocation time rather than capturing a stale global at construction.

Move production consumers in cohesive slices. Temporary request-scoped bridges may carry dependencies across unchanged static helpers; do not replace multiple globals with an injectable service locator. Completion means the supported production CLI and local MCP execution paths no longer install workspace-specific process-wide defaults. Keep legacy context APIs for callers that explicitly use them. Request-local session budgets and deliberate test fault scopes may continue to use AsyncLocal.

An explicitly absent contributor or sink in an injected runtime stays absent; it must not fall through to a process default. Capture the workspace root in that runtime's configuration resolver rather than retaining a delegate that consults mutable `WorkspaceSetup.Root`. Session accounting and ephemeral memories live for the command/server session, not one tool call; separate runtimes must not share that mutable state. Repeated initialization is idempotent or replaces an old pipeline only after its users have quiesced.

### Shutdown and isolation

MCP event-sink calls that are currently awaited remain awaited. Do not detach durable or indexing acknowledgments as an optimization. Background work currently includes fact-cache flush/rebuild and maintenance scheduling; each admitted job must retain the runtime/services it actually needs.

Terminal shutdown stops foreground admission and settles active handlers, stops/cancels maintenance and awaits its active invocation, then drains background work while dependencies remain usable. Dispose the owned provider/plugin and store only after their users finish, followed by owned logging resources. Preserve the existing CLI 10-second drain budget and cancellation grace. A failed/timed-out drain is reported as incomplete; it must not be treated as proof that old work stopped. The current nonterminal drain behavior, which may reopen admission with a new token, remains a separate compatibility contract.

If the terminal deadline expires, keep referenced resources alive for eventual completion/cleanup while the process remains alive; do not dispose a provider/store underneath active work or reopen that runtime. Process-exit cleanup remains best effort and cannot produce a false successful-drain result. Preserve current command exit/deadline behavior unless existing tests establish a more specific contract.

Do not alter cross-process storage admission or freshness. Shared disposable caches may remain shared where their contracts require it; workspace-specific jobs and mutable service selection must not be taken from another runtime's defaults.

Acceptance: two isolated runtimes can perform operations and shut down independently without changing each other's store/provider/sinks/session state; cancellation and drain-timeout tests prove no use-after-disposal; startup-failure cleanup and borrowed-resource tests prove ownership; shared object references are disposed once; plugin failure/disposal tests retain fallback behavior; CLI exit and stdio lifecycle checks pass. Legacy callers still work through their documented compatibility path. No benchmark run is needed.

## Stage 5: limited standard-infrastructure adoption

Adopt BCL `TimeProvider` for retry and breaker timing, defaulting to `TimeProvider.System`. Use elapsed time for cooldown durations and UTC for HTTP-date `Retry-After`; delays remain cancellable. Preserve old public signatures through forwarding overloads where required. Fake time is a test dependency only. Do not rewrite unrelated recorded timestamps.

Then evaluate `Polly.Core` for HTTP retries in an isolated prototype. The comparison must preserve retry counts, transient-result/exception selection, cancellation, Retry-After, fresh requests, response disposal, jitter/backoff bounds, and diagnostics. Keep file-lock/publication retry behavior outside this experiment. The prototype does not automatically replace the consecutive-failure circuit breaker: Polly's ratio/window policy would be a separate behavior decision.

A package adoption is acceptable only when it deletes the superseded custom engine, preserves the stated semantics, passes applicable tests and trimming/native checks, and has a documented dependency/publish-footprint delta. Do not keep two production retry implementations behind a new framework. If the evidence is inconclusive, keep the current engine and report the limitation.

Candidate versions must be selected against the repository's net10 target at implementation time. The review's inspected Polly version demonstrated that a lightweight dependency graph is possible; it is not a version pin. Do not add Microsoft.Extensions.Resilience/Http.Resilience solely for their brand when their extra telemetry/handler functionality is unused.

Tokenizers, IEmbeddingGenerator adapters, and IMemoryCache replacements remain deferred candidates, not implementation deliverables of this design. They need a concrete consumer or parity/footprint benefit first. Authoritative ephemeral memories, vector freshness, durable writes, journals, and NMP codecs are not generic caches and stay under their current contracts.

## Delivery and verification boundaries

Implement in the agreed stage order with separate reviewable changes. Do not mix new data semantics, runtime ownership, and package replacement into one commit. Update living documentation and meaningful regression tests with each stage. Existing unrelated local changes and paused benchmark artifacts remain outside these commits.

Use focused tests for each contract, then the normal solution suite and maintained release-contract/native checks for a release candidate containing the changes. Configuration, retirement, naming, and ownership tests use local fixtures/fakes; they do not require restarting benchmark jobs or contacting model services. Publication remains separately authorized.

Success is fewer active feature paths and duplicated infrastructure responsibilities with preserved storage behavior. Failure includes lost legacy data, a changed durable format hidden in a rename, leaked secrets, settings dropped by a new binder, disposal racing background work, or added dependencies that leave the same custom machinery in place.

## Decisions left to the builder

The planner may choose internal filenames/folders, narrow service names, commit/task boundaries, and test fixture placement while preserving this contract. It may choose whether an owned queue needs BCL Channels after examining actual scheduler behavior; a queue rewrite is not required for its own sake. It may remove an unused Binder reference only after checking all consumers and the resulting dependency graph.

Material changes to persona compatibility, public API removal, retry/breaker semantics, durable formats, or benchmark execution require a revised design rather than being treated as implementation details.
