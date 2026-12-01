# Stored Persona Retirement Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Retire persona authoring and automatic prompting while preserving explicit legacy access, deletion, backups, and recovery.

**Architecture:** Keep `/agent/` reserved and put its authoring permission in one internal Core policy. Retain a narrow compatibility inventory and the existing transactions/codecs; local and shared adapters preserve their current validation, privacy, admission, and freshness boundaries. Do not convert personas into skills or rewrite stored data.

**Tech Stack:** .NET 10, existing Core/MCP/CLI projects, xUnit and FluentAssertions; no new packages.

**Spec:** `docs/superpowers/specs/2026-12-01-architecture-simplification-design.md`, Stage 2 and global constraints.

## Global Constraints

- The existing 0.6.0 version remains unchanged.
- Preserve NMP/2 and active durable JSON schemas, identifiers, enum strings, filenames, checksums, limits, and recovery authorization.
- Preserve workspace admission and locking order, proven-commit handling, uncertain-outcome evidence, freshness checks, and rollback proof.
- Keep the ten workspace and ten shared MCP tool families and their names. Preserve existing command forms and ordinary-memory/skill behavior except where persona retirement is explicitly specified.
- Benchmark work remains paused. Nothing in this design authorizes publication or a benchmark restart.
- Preserve unrelated edits. Apart from the explicitly approved unused `EmbeddedPrompts.LoadAllAgentFiles()` removal, this plan changes no public CLR signature or durable schema; new helpers are internal. Use the existing friend-assembly declarations, not new public APIs.
- Preserve the user's execution preference: a separate implementer and reviewer for each task. Commit only each task's explicit files after its checks pass; do not use `git add .`.

## Review Focus

- Two physical representations of one persona: Markdown wins recall with a collision warning; inventory exposes both, and deletion refuses (Task 1).
- Sidecar-less legacy data, BOM text, and case-only physical names: inventory cannot depend solely on indexed entries or silently collapse distinct files (Task 1).
- Disabled shared bases and retained recovery evidence: existing privacy/admission errors precede retirement and disclose no private paths (Task 2).
- Persona as the second link endpoint or a legacy path alias: neither endpoint, event sink, nor metadata is changed (Task 2).
- Old prepared/committed journals and unknown sidecar members: recovery and full bundles retain their original guarantees after authoring disappears (Task 4).

---

### Task 1: Nonmutating legacy access and deliberate deletion

**Files:** Create `src/Scrinia.Core/LegacyPersonaInventory.cs`, `tests/Scrinia.Tests/LegacyPersonaFixture.cs`, `tests/Scrinia.Tests/LegacyPersonaCompatibilityTests.cs`, `tests/Scrinia.Tests/Shared/SharedPersonaCompatibilityTests.cs`. Modify `src/Scrinia.Mcp/MemoryTools.Agent.cs`, `src/Scrinia.Mcp/RawFileEntityContent.cs`, `src/Scrinia/Commands/TrackingCommands.cs`, `src/Scrinia.Core/Configuration/SharedMemoryOperations.cs`, `src/Scrinia.Core/Configuration/SharedBaseRuntimeContracts.cs`, `src/Scrinia.Mcp/Shared/SharedOperations.cs`, `tests/Scrinia.Tests/TrackingMigrateLegacySweepTests.cs`.

**Interfaces:** New internal `LegacyPersonaMember(MemoryAddress Address, string BodyPath, string? MetaPath, bool IsMarkdown)` and `LegacyPersonaInventory.Enumerate(IMemoryStore store, WorkspaceLease lease, CancellationToken ct) : IReadOnlyList<LegacyPersonaMember>` expose physical candidates, not trusted content; assert the supplied lease belongs to the workspace. Keep existing `ReadAgentAsync(string, CancellationToken)`, `ListAgents()`, and `DeleteAgentAsync(string, CancellationToken)` entry points. Reuse `SharedMemoryOperations.RequireEntry`, shared inventory/snapshot records, and existing warning/description fields; add no wire fields.

- [ ] Add the new test-only `LegacyPersonaFixture.SeedMarkdown(string workspaceRoot, string name, string body, string metadataJson = "{}") : void`, `SeedLegacyAsync(IMemoryStore store, string name, string body) : Task`, and `Snapshot(string workspaceRoot) : Dictionary<string, byte[]>`. Use `PathRouter`, `Nmp2ChunkedEncoder`, and `WriteArtifactAsync`; snapshots cover authoritative files/history/index bytes, excluding transient lock files. Reuse `TestHelpers.StoreScope` and `SharedOperationFixture` from `Shared/SharedOperationTests.cs`.
- [ ] Add tests `LegacyRecall_DoesNotPromoteOrRewriteIndex`, `Collision_RecallsMarkdownListsBothAndRefusesForget`, `UnambiguousForget_UsesTheMatchingRepresentation`, and `Inventory_IncludesSidecarlessAndCaseDistinctMembers`. Parameterize BOM/no-BOM, metadata extension members, Markdown/NMP/both, and actual filesystem case sensitivity. Assert:
  ```csharp
  after.Should().BeEquivalentTo(before); // recall/list and collision refusal
  recall.Should().Contain("markdown body").And.Contain("legacy"); // collision warning
  inventory.Should().Contain(".md").And.Contain(".nmp2");
  refusal.Should().Contain("LEGACY_PERSONA_CONFLICT");
  ```
  `LEGACY_PERSONA_CONFLICT` is a new operation-level error value, carried through existing envelopes; its guidance says to back up both representations and resolve them manually. On unambiguous deletion assert only the selected representation and the history covered by its existing delete contract are removed.
- [ ] Add equivalent shared tests using `SharedOperationFixture.Restart()` after raw fixture seeding. Preserve current shared validation for corrupt/missing sidecars: report such candidates in inventory as unavailable, never silently trust them. Shared recall of valid overlapping representations selects Markdown with an existing-envelope warning; shared deletion refuses before `CommitMutationUnderLease`.
- [ ] Add `TargetedPersonaSearch_PreservesLegacyAccessAndRetirementLabels` for local `/agent/` search/list dispatch and the currently supported shared search matches; assert no authoring advice or automatic follow-up, and do not broaden unrelated search semantics. Add `TrackingMigration_DoesNotPromoteLegacyPersonas` using `WorkspaceSetup.OverrideRoot` with `finally` restoration and the real `TrackingCliCommands.MigrateLegacy` command.
- [ ] Run `rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~LegacyPersonaCompatibilityTests|FullyQualifiedName~SharedPersonaCompatibilityTests|FullyQualifiedName~TrackingMigrateLegacySweepTests"`; expect failures for promotion, incomplete inventory, or ambiguous deletion.
- [ ] Implement physical inventory under existing admission and path-containment rules, covering Markdown and legacy NMP candidates without rebuilding indexes. Decode legacy NMP in place when Markdown is absent; keep current metadata/recovery validation before serving content. Retain both physical entries in shared inventory, mark their representation in existing description/warning fields, and choose Markdown explicitly rather than enumeration order. For case-only ambiguity, do not guess a destructive target; use the conflict result.
- [ ] Delete `PromoteLocalAgentAsync` and `SweepLegacyAgentsAsync` plus the tracking command's sweep invocation. Rename the internal raw-content source `PromotedAgent` to `LegacyAgent`; no persisted discriminator changes. Implement unambiguous Markdown deletion through the existing file-entity coordinator and legacy NMP deletion through the store's existing deletion path, with collision checks under the mutation admission/locks. Keep orphan-sidecar deletion behavior where unambiguous. Replace obsolete sweep-success assertions with the real command preservation test.
- [ ] Rerun the focused command and `rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~AgentFileEntityTests|FullyQualifiedName~ReservedPathDispatcherTests|FullyQualifiedName~SharedOperationBoundaryTests|FullyQualifiedName~Tracking"`; expect all selected tests to pass.
- [ ] Stage only this task's files and commit `fix: preserve legacy personas without automatic promotion`.

### Task 2: One retirement policy at real mutation boundaries

**Files:** Create `src/Scrinia.Core/RetiredPersonaPolicy.cs`, `tests/Scrinia.Tests/PersonaRetirementTests.cs`. Modify `src/Scrinia.Mcp/ReservedPathDispatcher.cs`, `src/Scrinia.Mcp/MemoryTools.Core.cs`, `src/Scrinia.Mcp/MemoryTools.Agent.cs`, `src/Scrinia.Mcp/MemoryTools.Links.cs`, `src/Scrinia.Core/Configuration/SharedMemoryOperations.cs`, `src/Scrinia.Mcp/Shared/SharedOperations.cs`, `tests/Scrinia.Tests/CliReservedPathParityTests.cs`, `tests/Scrinia.Tests/FileEntityLinkTests.cs`, `tests/Scrinia.Tests/ReservedAppendIntegrityTests.cs`, `tests/Scrinia.Tests/AgentFileEntityTests.cs`, `tests/Scrinia.Tests/Shared/SharedOperationBoundaryTests.cs`, `tests/Scrinia.Tests/Shared/SharedErrorPrecedenceTests.cs`.

**Interfaces:** New internal `RetiredPersonaPolicy.IsPersona(MemoryAddress address) : bool` and `ForbidsAuthoring(string operation, MemoryAddress address, MemoryAddress? destination = null) : bool`; recognize persistent `agent` first segments case-insensitively after existing canonicalization. Canonical operation names are `remember`, `store`, `append`, `replace`, and `link`; check either endpoint for `link`. Existing copy/import/export/compact restrictions remain in their existing routing. Constants `ErrorCode = "RESERVED_PATH_OPERATION_FORBIDDEN"` and `Message` contain the exact approved copy below. Consume Task 1's fixture/inventory, not persona-authoring tools, to seed legacy data.

- [ ] Add `AuthoringMatrix_RejectsWithoutMutation` over MCP remember/replace/internal append, real CLI store/append/link adapters, and shared remember/replace/append/link. Cover `/agent/name`, `/AGENT/name`, supported legacy aliases accepted by existing parsers, root/invalid names, both link orientations, missing destinations, and ordinary/skill controls. Snapshot authoritative bytes/directories before each call; assert forbidden error, no ordinary-memory fallback, unchanged bytes, and zero event-sink calls (new local counting `IMemoryEventSink` fake in the test file).
- [ ] Add `Retirement_PreservesSyntaxPrivacyAndRecoveryPrecedence`: use the existing `SharedErrorPrecedenceTests` stage ordering, disabled-base fixture, retained file-entity/bundle evidence fixtures, malformed input, and a private sentinel path. Assert the original syntax/privacy/recovery error wins where applicable, private identifiers are absent, and no publisher/event sink runs. Assert permitted ordinary/skill operations still succeed.
- [ ] Run `rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~PersonaRetirementTests|FullyQualifiedName~CliReservedPathParityTests|FullyQualifiedName~SharedErrorPrecedenceTests"`; expect currently accepted persona writes/link calls to fail assertions.
- [ ] Implement the policy at dispatcher and actual internal local `Remember`, `AppendChunks`, and `Link` mutation entry points, and inside shared `Mutate` after existing validation/admission/freshness checks but before publication. Preserve existing malformed-name/content checks and recovery precedence; admission must not create a new persona directory merely to refuse it. Reject both link endpoints before either metadata update. Use existing error builders and shared mutation certainty `None`; do not add a low-level bypass switch.
  ```text
  Stored-agent authoring is retired. Put assistant instructions in your harness configuration, reusable procedures in /skill/, and facts in ordinary memory paths.
  ```
- [ ] Remove the inline `/agent/` writer and `WriteAgentAsync`/`AppendAgentAsync` after all supported callers reject them. Keep `agent` path classification, read/list/delete code, codecs, and validated bundle/recovery writers. Shared file-entity publication still supports legacy deletion/recovery, not ordinary authoring. Do not route retired paths into ordinary NMP storage.
- [ ] Adapt affected tests in the named files: retain skill append/link tests; turn persona authoring tests into refusals; seed persistence/recovery fixtures with Task 1's raw helper or the existing `FileEntityTransactionCoordinator`, rather than a now-forbidden tool. Run `rtk proxy rg -n 'WriteAgentAsync|AppendAgentAsync|PromoteLocalAgentAsync|SweepLegacyAgentsAsync|MemoryRemember\("/agent/' tests src` and fix compile references/legacy fixture setup in each reported test file, staging only those necessary fixture edits. Do not remove recovery coverage to get a green suite.
- [ ] Run `rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj`; expect the complete default core/MCP/CLI test project to pass, with no live services.
- [ ] Stage only this task's policy, adapters, and affected tests; commit `feat: retire stored persona authoring across local and shared tools`.

### Task 3: Remove automatic prompting and update public guidance

**Files:** Modify `src/Scrinia.Mcp/MemoryTools.Lifecycle.cs`, `src/Scrinia.Mcp/MemoryTools.cs`, `src/Scrinia.Mcp/EmbeddedPrompts.cs`, `src/Scrinia.Mcp/ScriniaPrimer.cs`, `src/Scrinia.Mcp/prompts/guide.md`, `src/Scrinia.Mcp/prompts/scrinia-memory-skill.md`, `README.md`, `AGENTS.md`, `docs/getting-started.md`, `docs/cli-reference.md`, `docs/troubleshooting.md`, `tests/Scrinia.Tests/PublicGuidanceContractTests.cs`, `tests/Scrinia.Tests/Mcp/RestoreEnvelopeTests.cs`.

**Interfaces:** Preserve `Guide`/`MemoryRestore` signatures and envelope fields; remove only persona follow-up selection. Keep built-in skill resource names/URIs, filesystem AGENTS.md generation, and harness hooks. `LoadAllAgentFiles()` has no in-repository consumer; remove this unused resource loader as explicitly approved by Stage 2, without deleting other public helpers.

- [ ] Add `GuideAndRestore_DoNotNominateStoredPersonas` with Markdown/NMP personas plus patterns, sessions, and a checkpoint; assert persona paths are absent from `followUp` while the other existing selections and skill listing remain. Add `Guidance_ExplainsRetirementWithoutAdvertisingPersonaWrites`; assert the embedded guide/primer, public tool descriptions, and living docs identify `/agent/` as legacy access, refer assistant behavior to harness configuration, and preserve ordinary-memory and skill examples.
- [ ] Keep all setup/scaffold generation unchanged unless an actual persona-authoring example is present; test generated `AGENTS.md` instructions as filesystem guidance, never as stored `/agent/` content.
- [ ] Run `rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~PublicGuidanceContractTests|FullyQualifiedName~RestoreEnvelopeTests"`; expect the old follow-up and guidance assertions to fail.
- [ ] Remove the restore persona enumeration block and unused embedded loader. Update the named guidance together, including a short legacy-access/collision/deletion note and the distinction between full bundle export and a complete filesystem backup including `versions/`. Update obsolete contributor `AgentTopics`/persona-authoring statements; leave historical plans/reviews unchanged. Preserve generated harness instructions and all seven built-in skills.
- [ ] Run the focused command, then `rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~GuideSizeTests|FullyQualifiedName~PackageContentTests|FullyQualifiedName~AgentsMdWriterTests|FullyQualifiedName~AgentArtifactSetupTests|FullyQualifiedName~AgentHookSetupTests|FullyQualifiedName~SharedToolCountTests"`; expect all selected checks to pass. Inspect remaining `/agent/` guidance hits for compatibility wording, not blanket removal of the word “agent”.
- [ ] Stage only this task's guidance, loader, restore, and test files; commit `docs: replace stored persona guidance with harness ownership`.

### Task 4: Prove backup and recovery compatibility after retirement

**Files:** Modify `tests/Scrinia.Tests/BundleV2Tests.cs`, `tests/Scrinia.Tests/BundleRestoreJournalTests.cs`, `tests/Scrinia.Tests/ReservedAppendIntegrityTests.cs`, `tests/Scrinia.Tests/FileEntityTransactionTests.cs`; use Task 1's fixture. Production bundle codecs/coordinators, `PathRouter`, `DurableFormats.AgentMeta`, and source-generated metadata registrations remain unchanged unless a failing preservation test exposes a necessary compatibility integration correction.

**Interfaces:** Exercise existing `BundleFormatService`, `FileEntityTransactionCoordinator`, fault seams, and `BundleRestoreCoordinator` through their current test fixtures; no new restoration entry point, permission flag, format version, or serializer shape.

- [ ] Add `RetiredPersonaBundle_RoundTripsUnknownMetadataAndPreservesExistingHistory`: use `BundleV2Tests.CreateDiskFile`/`WriteZipText` patterns, distinct Markdown/NMP identities, unknown metadata members, and `versions/` sentinels. Assert full import/export preserves declared agent bodies/sidecars, existing overwrite semantics, and untouched target history; assert bundle contents exclude history and filtered topic imports do not mutate file entities.
- [ ] Extend existing prepared/committed agent recovery tests in `ReservedAppendIntegrityTests` to seed journals through the coordinator/fault seams rather than retired append calls. Assert prepared rollback restores exact prior bytes; committed cleanup retains committed bodies and predecessor archives; uncertain/malformed/forward-version evidence remains blocking and retained. Exercise recall, explicit deletion, and full bundle restore as permitted recovery routes.
- [ ] Run `rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~BundleV2Tests|FullyQualifiedName~BundleRestoreJournalTests|FullyQualifiedName~ReservedAppendIntegrityTests|FullyQualifiedName~FileEntityTransactionTests"`; preserve existing tests for unauthorized journal targets and invalid snapshots. Any failure must be fixed at the compatibility integration boundary, never by skipping agent members or relaxing recovery validation.
- [ ] Run `rtk proxy dotnet test Scrinia.sln`; expect no failures. The parent plan owns the final matching Release build, release-contract check, and native CI evidence. Do not run contracts against stale Release output or add live model/benchmark gates here.
- [ ] Stage only this task's regressions and any specifically justified compatibility correction; commit `test: preserve legacy persona bundles and recovery after retirement`.

## Handoff

Plan only; obtain the parent's/user's plan review before implementation. Execute after Stage 1 configuration work, with a separate implementer and reviewer per task, then hand the integrated retirement change to Stage 3 cleanup. Benchmark jobs remain paused and publication remains unauthorized.
