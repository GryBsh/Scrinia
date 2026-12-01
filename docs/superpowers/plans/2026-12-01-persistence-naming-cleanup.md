# Persistence Naming Cleanup Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Delete unused result scaffolding and replace phase labels with responsibility names without changing persistence behavior.

**Architecture:** Keep current Core/MCP/CLI boundaries and transaction coordinators. Remove unused adapters, rename active internal contracts, and give shared fault injection its own owner.

**Tech Stack:** .NET 10, C#, System.Text.Json source generation, xUnit; no new dependencies.

**Spec:** `docs/superpowers/specs/2026-12-01-architecture-simplification-design.md`, stage 3; execute after stages 1–2.

## Global Constraints

- The existing 0.6.0 version remains unchanged. Benchmark work remains paused; no publication.
- Preserve NMP/2 and active durable JSON schemas, identifiers, enum strings, filenames, checksums, limits, and recovery authorization.
- Preserve workspace admission and locking order, proven-commit handling, uncertain-outcome evidence, freshness checks, and rollback proof.
- Keep native ML dependencies optional. Do not add hosting or a DI container dependency to Core.
- Leave unrelated changes alone. Preserve public `CircuitBreakerRegistry` behavior and public static compatibility APIs.
- Use a separate implementer and reviewer for each task, then whole-stage review. Scope each commit to that task's files/hunks; shell commands start with `rtk`.

## Review Focus

- Warning commits still return their original successful MCP envelopes, including operation IDs and recovery paths (task 1).
- Raw snapshot bytes/hashes remain protected after deleting the unused member carrier (task 1).
- Existing participant journals recover without rewritten field names or enum strings (task 2).
- Once-only faults retain parent/child-flow semantics and sibling isolation (task 3).
- Low-level durable append faults still reach the real publication boundary and preserve original data (task 3).

---

### Task 1: Remove unused result and carrier scaffolding

**Files:** Delete `src/Scrinia.Core/B0Result.cs`, `B0Vocabulary.cs`, `RecoveryMember.cs`; modify `src/Scrinia.Mcp/MemoryTools.Core.cs`, `MemoryTools.Lifecycle.cs`, `MemoryTools.Skills.cs`, and `src/Scrinia.Core/ImportMemoryResult.cs` comments. Tests: `tests/Scrinia.Tests/B0ResultFacadeMappingTests.cs`, `B0CompatibilityHarness.cs`, `B1CompatibilityHarness.cs`, `B6CarrierInvarianceTests.cs`, `B0ResultWrapperTests.cs`, `B0OutcomeVocabularyTests.cs`, `RecoveryMemberCarrierTests.cs`.

**Interfaces:** Consume existing `WholeMemoryResult.Outcome`, `.OperationId`, `.Warning`, `.Recovery`; no replacement result facade. Public tool signatures and response fields remain unchanged.

- [ ] Preserve/rename live envelope tests to `MemoryTransactionEnvelopeTests.cs`; remove only wrapper-only assertions. Preserve real compatibility tests as `DurableCompatibilityTests.cs` and `MemoryCompatibilityTests.cs`, and carrier isolation tests as `ArtifactCarrierContractTests.cs`. Move the actual `RawMemberSnapshot.Capture` hash assertion out of the deleted carrier test.
- [ ] Pin `Remember_WarningEnvelopePreservesRecovery` and `Compact_WarningEnvelopePreservesRecovery` using existing fixtures: `Assert.Equal("success_with_warning", response.Status); Assert.Equal(expectedOperationId, response.OperationId);` compare normalized full YAML with existing goldens. `RawSnapshot_CapturePreservesBytesAndHash`: assert original bytes and `SHA256.HashData(raw.Bytes)` match the captured snapshot.
- [ ] Run baseline: `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~MemoryTransactionEnvelopeTests|FullyQualifiedName~DurableCompatibilityTests|FullyQualifiedName~MemoryCompatibilityTests|FullyQualifiedName~ArtifactCarrierContractTests"`; expect PASS before deleting implementation-only scaffolding.
- [ ] Change the two `FromWhole` consumers to inspect `WholeMemoryOutcome.SuccessWithWarning` directly. Delete dead types and the five B0/RecoveryMember JSON roots; delete wrapper-only test files and stale comments. Do not remove `RawMemberSnapshot`, `RecoveryMemberSnapshot`, or active result roots.
- [ ] Repeat the focused command; expect PASS with unchanged goldens. Reviewer checks production references and that substantive tests survived.
- [ ] Commit only this change: `rtk git commit -m "refactor: remove unused persistence result scaffolding"` after scoped staging.

### Task 2: Rename active recovery and maintenance contracts

**Files:** Modify `src/Scrinia.Core/RecoveryContracts.cs`, `RecoveryDiscovery.cs`, `MaintenancePlanner.cs`, `MultiMemoryTransaction.cs`, `MultiMemoryTransactionRecord.cs`, `MultiMemoryTransactionCoordinator.cs`, `TransactionalParticipantSerialization.cs`; `src/Scrinia/Services/TransactionalParticipantAdapter.cs`, `TransactionalParticipantRegistry.cs`. Update their existing tests, especially `RecoverySerializationTests.cs`, `MultiMemoryTransactionContractTests.B4.cs`, `TransactionalParticipantRecoveryTests.cs`, `TransactionalParticipantRegistryTests.cs`, `MultiMemoryTransactionRecoveryTests.cs` under `tests/Scrinia.Tests/`.

**Interfaces:** Internal CLR renames only; preserve method signatures and durable member names. Apply this complete mapping:

| Existing prefix/type | Replacement |
| --- | --- |
| `B2RecoveryMaintenanceProjection`, `B2RecoveryMaintenanceAdapter`, `IB2RecoveryMaintenanceAdapter` | `RecoveryMaintenanceProjection`, `RecoveryMaintenanceAdapter`, `IRecoveryMaintenanceAdapter` |
| `B3CoordinatorMaintenanceProjection`, `B3CoordinatorMaintenanceAdapter`, `IB3CoordinatorMaintenanceAdapter` | `TransactionMaintenanceProjection`, `TransactionMaintenanceAdapter`, `ITransactionMaintenanceAdapter` |
| `B4ParticipantMaintenanceProjection`, `B4ParticipantMaintenanceAdapter`, `IB4ParticipantMaintenanceAdapter` | `ParticipantMaintenanceProjection`, `ParticipantMaintenanceAdapter`, `IParticipantMaintenanceAdapter` |
| `B4RejectedParticipantMaintenanceProjection`, `B4QuarantineMaintenanceProjection` | `RejectedParticipantMaintenanceProjection`, `ParticipantQuarantineProjection` |
| `B4Validation`, `B4ParticipantRecoveryState`, `B4ParticipantRehydrationRequest`, `B4ParticipantRequestMetadata` | `TransactionalParticipantValidation`, `TransactionalParticipantRecoveryState`, `TransactionalParticipantRehydrationRequest`, `RejectedParticipantRequestMetadata` |
| `B3Outcomes`, `AdmittedB4Outcomes`, `NonAdmittedB4Outcomes` | `MemoryParticipantOutcomes`, `AdmittedTransactionalOutcomes`, `RejectedTransactionalOutcomes` |

- [ ] Add `TransactionJournal_PreRenameFixtureRoundTripsAndRecovers` to `MultiMemoryTransactionRecoveryTests.cs` using a frozen existing-format fixture at `tests/Scrinia.Tests/Fixtures/persistence/transaction-participants-v1.json`: assert format `scrinia.multi-memory-transaction`, version `1`, unchanged serialized property/enum values, preserved prepared/rejected participant identities, and the existing verified recovery outcome. No regeneration of expected JSON after renames.
- [ ] Run baseline: `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~RecoverySerializationTests|FullyQualifiedName~MultiMemoryTransaction|FullyQualifiedName~TransactionalParticipant"`; expect PASS.
- [ ] Apply the mapping, including source-gen type roots, local variable names, and role-based diagnostic wording. Rename `MultiMemoryTransactionContractTests.B4.cs` to `MultiMemoryTransactionContractTests.Participants.cs`; rename phase-prefixed test classes by their existing contract. Do not rename durable JSON members, filenames, schema identities, or enum strings. Historical plans/reports stay historical.
- [ ] Repeat the focused command; expect PASS. Reviewer compares old/new fixture serialization and recovery, not only compilation.
- [ ] Commit: `rtk git commit -m "refactor: name recovery components by responsibility"` after scoped staging.

### Task 3: Move shared fault dispatch below the store

**Files:** Rename `src/Scrinia.Core/B0FaultSeam.cs` to `PersistenceFaultInjector.cs`; modify `DurableFile.cs`, `FileMemoryStore.cs`, `FileEntityTransactionCoordinator.cs`, `WholeMemoryTransactionCoordinator.cs`, `MultiMemoryTransactionCoordinator.cs`; rename `tests/Scrinia.Tests/B0FaultSeamTests.cs` and `B0FaultSeamCoverageTests.cs` to `PersistenceFaultInjectorTests.cs` and `PersistenceFaultBoundaryTests.cs`; update `DurableWritePhaseMappingTests.cs` and remaining fault callers. Update `docs/architecture/core.md` and `src/Scrinia.Core/Resilience/CircuitBreakerRegistry.cs` XML documentation only for legacy registry status.

**Interfaces:** `internal static class PersistenceFaultInjector` retains existing scheduler/map signatures. Add `internal static Exception? InjectAppendFault(AppendFaultPoint point, string operationId, string path)` and `internal static void InjectWholeFault(WholeMemoryFaultPoint point, string path)`, plus existing delegate-shaped `AppendFaultInjector`/`WholeMemoryFaultInjector` properties. `FileMemoryStore` test convenience APIs forward; no shared injection state remains owned there.

- [ ] Preserve actual boundary tests; add `OnceFault_InChildFlowPreservesContextLocalParentSchedule`, `FileEntityOnceFault_IsConsumedAcrossChildFlow`, and `ParallelFaultScopes_DoNotClearEachOther`. Assert respective second dispatch is present, absent, and unaffected; use barriers, not sleeps. `DurableAppendFault_RollsBackOriginalPair` asserts exact original body/sidecar bytes and retained evidence when rollback is deliberately made uncertain.
- [ ] Run baseline fault tests with `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~PersistenceFault|FullyQualifiedName~DurableWritePhaseMapping|FullyQualifiedName~CommittedAbsentMemberRecovery"`; existing behavior assertions should pass.
- [ ] Move dispatch and both AsyncLocal delegate stores into the renamed injector. `DurableFile` calls it directly. Preserve fault precedence, enum/tag mapping, mutable versus immutable scheduling, clear/reset behavior, and all durable I/O. Document `CircuitBreakerRegistry` as a supported legacy construction-path registry; do not delete or change its API.
- [ ] Repeat focused tests; run `rtk proxy dotnet test Scrinia.sln` and `rtk proxy dotnet build Scrinia.sln -c Release`; expect zero failures. Search `src` for phase-prefixed active declarations and confirm none remain; inspect `DurableFile` for no `FileMemoryStore` fault dependency. Reviewer checks scoped diff and unchanged storage guarantees.
- [ ] Commit: `rtk git commit -m "refactor: give persistence fault injection an explicit owner"` after scoped staging. Run maintained release-contract/native checks later on the combined release candidate; do not publish or run benchmarks.
