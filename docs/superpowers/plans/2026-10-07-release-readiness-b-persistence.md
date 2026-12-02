# Tracking Recovery and NMP Integrity Implementation Plan

> Historical plan, preserved during repository cleanup on 2026-12-02. The original
> instructions, status statements and unchecked tasks below record the plan at its
> stated date; they are not a current work queue, completion evidence, or authorization
> to execute it. Consult the current release assessment and later implementation history
> before reusing any proposed step.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make tracking decisions recoverable and NMP parsing strict without weakening existing memory transaction protection.

**Architecture:** Add a bounded tracking journal codec and a small coordinator used by the existing migration service. Gate configuration and persistent storage at their existing lock boundaries. Share one strict NMP header parser and one forward body scanner across decode/append paths.

**Tech Stack:** .NET 10, source-generated System.Text.Json, existing DurableFile/FileLock/WorkspaceLease, xUnit.

**Spec:** [Approved design §§3–4](../specs/2026-10-07-release-readiness-remediation-design.md); [coordinator](2026-10-07-release-readiness-remediation.md). Requires Tasks 1–3.

## Global Constraints

- No `IMemoryStore` signature changes or runtime Git calls. Retain the existing tracking precedence and policy result contracts.
- Journal version **1**; fixed four relative member names; **16 MiB** per state, **128 MiB** total, **192 MiB** serialized; operation ID **64 UTF-8 bytes** maximum.
- Lock order: exclusive workspace admission, configuration lock, then transaction work. Config-only writers never acquire workspace admission while holding the config lock.
- A durable committed decision remains success when cleanup fails. An uncertain decision retains evidence; readable bytes alone do not prove durability.
- Legacy exact `complete\n` is retained with `CONFIG_RECOVERY_REQUIRED`; malformed/bare `complete` is also retained. Bounded complete legacy prepared records can replay only their fixed target set.
- Full NMP verification always checks declared length, including **0**, and CRC32. **64 MiB** decoded maximum; **100,000** chunks maximum. CRLF/LF/mixed newlines and valid empty artifacts stay supported.

## Review Focus

1. Duplicate JSON keys, missing state versus empty state, or arithmetic overflow must refuse before mutation — Task 4.
2. Commit rename succeeds but fsync or cleanup fails — Task 5 distinguishes committed, uncertain and compensated outcomes.
3. Cached reads, concurrent ordinary config writes and restart admission must not bypass retained evidence — Task 6.
4. A syntactically invalid CRC or zero-length lie must not disable integrity verification — Task 7.
5. Mixed newlines, false markers inside payload, repeated footer and malformed predecessor append must preserve bytes or fail before mutation — Task 8.

---

## File map

New `Migration/TrackingRecoveryJournal.cs` owns serialized DTOs, bounds and validation; new `Migration/TrackingTransaction.cs` owns capture/publication/recovery; new `Migration/TrackingRecoveryRequiredException.cs` carries the retained journal path. Existing `LegacyMigrationState.cs` keeps policy classification and delegates transaction execution. `WorkspaceAdmission.cs` owns workspace lock entry; configuration authority owns its own write refusal. `Encoding/Nmp2Header.cs` owns header grammar; `Encoding/Nmp2BodyScanner.cs` owns structure and exact slice offsets. Strategy/chunk encoder remain the public entry points.

### Task 4: Define and validate tracking recovery evidence

**Files:** Create the journal and exception files above, `tests/Scrinia.Tests/TrackingRecoveryJournalTests.cs`; modify `src/Scrinia.Core/Configuration/ConfigJsonContext.cs`, `src/Scrinia.Core/Formats/DurableFormats.cs`, `tests/Scrinia.Tests/Formats/DurableFormatsRegistryTests.cs` and `tests/Scrinia.Tests/Formats/FormatVersionTests.cs`.

**Interfaces:** Internal records below; `TrackingRecoveryJournal.Serialize(TrackingJournal) -> byte[]`, `Read(string journalPath, string workspaceRoot) -> TrackingJournal`, `Validate(TrackingJournal) -> void`, `ThrowIfPresent(string workspaceRoot) -> void`. `Read` performs bounded input before deserialization, not `ReadAllBytes` followed by a size check. Codec failures throw internal `TrackingRecoveryRequiredException : IOException` with constructor `(string message, string? journalPath = null, Exception? innerException = null)` and read-only `JournalPath`. `ThrowIfPresent` positively distinguishes absence from an unreadable file/directory/link and never replays evidence.

- [ ] Define camel-case JSON names on these DTO properties (or a dedicated source-generation option on the type registration, without changing existing dictionary JSON). Add them to the existing Core `ConfigJsonContext`.

```csharp
internal sealed record TrackingState(bool Exists, long Length, string? Sha256, byte[]? Bytes);
internal sealed record TrackingMember(string Path, TrackingState Before, TrackingState After);
internal sealed record TrackingJournal(int Version, string OperationId, string Operation,
    string Decision, TrackingMember[] Members);
// Serialized names: version, operationId, operation, decision, members;
// member: path, before, after; state: exists, length, sha256, bytes.
// Absent state is exactly (false, 0, null, null); empty existing state has []
// and the SHA-256 of an empty byte sequence.
```

- [ ] Write these failing tests in `TrackingRecoveryJournalTests`; use the following local helpers in that class. Add a theory that changes one property at a time: version 0/2, operation other than `set`/`migrate`, decision other than `prepared`/`committed`, empty or >64-byte UTF-8 operation ID, missing/extra/duplicate member, path traversal, duplicate JSON properties at each nesting level, missing required properties, negative/mismatched length, bad SHA, inconsistent existence fields, 16 MiB+1 state, total bound, and 192 MiB+1 stream input. Use bounded streams for oversized serialized input, avoiding a large test allocation.

```csharp
private static TrackingState Present(byte[] bytes) => new(true, bytes.Length,
    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), bytes);
private static TrackingJournal Valid() => new(1, "test-op", "set", "prepared",
    new[] { "config.json", ".gitignore", ".gitattributes", "merge.config" }
        .Select(name => new TrackingMember(name, new(false, 0, null, null), Present([]))).ToArray());

[Fact]
public void ExistingEmptyStateIsNotAbsence()
{
    TrackingJournal journal = Valid();
    TrackingRecoveryJournal.Validate(journal);
    Assert.False(journal.Members[0].Before.Exists);
    Assert.True(journal.Members[0].After.Exists);
}

[Fact]
public void DuplicateMembersAreRefused()
{
    TrackingJournal journal = Valid();
    journal.Members[1] = journal.Members[0];
    Assert.Throws<TrackingRecoveryRequiredException>(() => TrackingRecoveryJournal.Validate(journal));
}
```

- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter FullyQualifiedName~TrackingRecoveryJournalTests`. Expected initial red: new codec unavailable or invalid records accepted. Record the actual failure.
- [ ] Implement bounded stream reading with a maximum+1 sentinel, then `Utf8JsonReader` validation using a separate property-name set for each object. Reject unknown properties and required-property omissions. Preflight encoded base64 lengths and aggregate decoded upper bounds before deserializing byte arrays; declared lengths do not authorize larger actual values. Validate all four members before returning; use ordinal fixed-name equality, checked sum of before/after decoded lengths, exact bytes/hash equality, and strict base64 handling. Validate `Exists=false` before decoding any state payload. Check every target's parent containment and actual link behavior; unreadable paths are not absence.

```csharp
const long MaxStateBytes = 16L * 1024 * 1024;
const long MaxTotalBytes = 128L * 1024 * 1024;
const long MaxJournalBytes = 192L * 1024 * 1024;
// During validation, sum only after checking each Length in [0, MaxStateBytes].
long total = 0;
foreach (TrackingMember member in journal.Members)
{
    total = checked(total + member.Before.Length + member.After.Length);
    if (total > MaxTotalBytes)
        throw new TrackingRecoveryRequiredException("Tracking journal exceeds its state limit.");
}
```

- [ ] Register `DurableFormats.TrackingJournal = new("tracking-journal", Current: 1, AbsentMeans: null, FormatDisposition.Refuse, FormatDisposition.Refuse)` and include it in the registry enumeration. Update exact registry expectations; legacy text is a separate explicitly recognized compatibility reader, never an absent JSON version default.
- [ ] Run the targeted codec and format-registry tests, then contributor gates. Commit only these paths: `feat: define bounded tracking recovery journal`.

### Task 5: Publish and recover complete tracking decisions

**Files:** Create `src/Scrinia.Core/Migration/TrackingTransaction.cs`, `tests/Scrinia.Tests/TrackingTransactionTests.cs`; modify `Migration/LegacyMigrationState.cs`, `DurableFile.cs` only if a replaced callback is needed for journal writes, and existing `LegacyMigrationServiceTests.cs`.

**Interfaces:** `TrackingTransaction.CommitLocked(string workspaceRoot, WorkspaceLease lease, string operation, IReadOnlyDictionary<string, byte[]?> after) -> LegacyMigrationResult`; `RecoverLocked(string workspaceRoot, WorkspaceLease lease) -> void`. Caller holds configuration lock and exclusive workspace lease. `after` has all four relative keys; null means positive intended absence. Internal helpers declared here: `CaptureState(string path) -> TrackingState`, `Matches(string path, TrackingState state) -> bool`, `Apply(string path, TrackingState state) -> void`, `Verify(string workspaceRoot, TrackingJournal journal, bool after) -> void`. The codec from Task 4 is the only new JSON authority. Recovery exceptions retain journal path.

- [ ] Add a deterministic reproduction for both service entry points. Start with local tracking, inject `BeforeDirSync` on the second journal publication (the committed replacement), and separately inject cleanup failure. Do not rely on the old ordinal "fourth write" once the new transaction writes four members. Scope injectors with `try/finally`; record journal decision and exact four member bytes before/after.

```csharp
[Fact]
public void LegacyCompleteEvidenceIsRetained()
{
    using var scope = new TestHelpers.StoreScope();
    string journal = Path.Combine(scope.WorkspaceDir, ".scrinia", ".tracking-recovery.json");
    File.WriteAllText(journal, "complete\n");
    LegacyFilesystemObservation result = new LegacyMigrationService().Inspect(scope.WorkspaceDir, null, null);
    Assert.Equal(ConfigurationErrorCode.ConfigRecoveryRequired, result.ErrorCode);
    Assert.Equal(ConfigurationExitClass.WriteFailure, result.ExitClass);
    Assert.Equal("complete\n", File.ReadAllText(journal));
}
```

- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter "FullyQualifiedName~TrackingTransactionTests|FullyQualifiedName~LegacyMigrationServiceTests"`. Initial red must reproduce the unsafe legacy cleanup/current commit rollback behavior.
- [ ] Implement capture of all before states and calculation/validation of all after states before journal publication. `CaptureState` catches only FileNotFound/DirectoryNotFound for absence. Publish prepared evidence durably before member writes. Use `DurableFile.AtomicWriteAllBytes` for existing states and `DeleteAndSync` for positively intended absence; verify all after images before publishing the committed decision. No exception handler may compensate after a commit publication attempt whose durability is uncertain.

```text
prepared write acknowledged -> apply all after images -> verify all after images
-> attempt committed replacement -> acknowledged durable commit -> cleanup

failure before commit attempt:
  validate retained prepared record and current states (before or after only)
  restore all before states, verify them, durably remove journal
  proven restoration => CONFIG_WRITE_FAILED; otherwise CONFIG_RECOVERY_REQUIRED

failure during commit attempt:
  do not restore before states
  verify complete after images and valid committed journal
  durably rewrite that same committed decision, then verify and clean up
  if proof/rewrite fails => CONFIG_RECOVERY_REQUIRED, retain evidence

failure after acknowledged commit:
  success + cleanup warning, retain journal if still present; never roll back
```

- [ ] On restart, validate the entire journal and all current member states before changing any member. Prepared evidence permits only known before/after bytes, then restoration and complete before verification. Committed evidence requires complete after verification and cleanup only. A third state refuses without changing any member. Legacy prepared replay uses bounded strict UTF-8/base64 and exactly four canonical fixed paths; preserve the known limitation that old records lack after hashes. Legacy complete records always refuse. Refresh workspace configuration cache only from verified durable state.
- [ ] Change existing Set/Migrate construction to build the four-key `after` map from existing policy logic, retaining unchanged member bytes where appropriate. Delegate mutation to `CommitLocked`; merge warnings and driver-unset arguments only when appropriate. Preserve `Changed=false` for no-op/proven rollback, true for a committed change. `Inspect` translates retained evidence into `CONFIG_RECOVERY_REQUIRED`/exit 4 before generic I/O/config catches. Task 6 supplies the final admission entry route; temporarily acquire the same workspace lock directly before configuration lock so this task is independently safe.
- [ ] Add table-driven fault cases for both Set and Migrate: each member write/delete; each durable write phase (`BeforeWrite`, `BeforeFlush`, `BeforeMove`, `BeforeDirSync`); prepared publication; committed replacement; journal cleanup before/after delete; failed compensation; restart after each retained outcome; byte mismatch/third-state on one later member; read failure; empty prior file versus missing file. Assert every member and journal, not only result codes. Re-run through a fresh service/cache scope. Use the existing `Scrinia.TestProcess` harness for at least prepared-crash and committed-cleanup restart cases.
- [ ] Run targeted fault/legacy tests and contributor gates. Commit `fix: preserve tracking decisions across recovery failures` with the exact Task 5 files.

### Task 6: Enforce tracking recovery admission for configuration and storage

**Files:** Modify `src/Scrinia.Core/{WorkspaceAdmission,FileMemoryStore}.cs`, `Configuration/{WorkspaceConfig,ConfigResults}.cs`, `Migration/LegacyMigrationState.cs`, existing CLI/MCP exception adapters identified by `rg 'ConfigResults.FromException|RestoreRecoveryException|BundleImportException' src`; create `tests/Scrinia.Tests/TrackingAdmissionTests.cs`; extend `tests/Scrinia.TestProcess/AdmissionCommands.cs` and existing `WorkspaceAdmissionTests.cs`.

**Interfaces:** Add `WorkspaceAdmission.EnterTracking(TimeSpan timeout, CancellationToken ct) -> WorkspaceLease`, exclusive and allowed to inspect its own tracking evidence. All other entry modes call `TrackingRecoveryJournal.ThrowIfPresent(workspaceRoot)` while holding their workspace lease. `EnterTracking` must still refuse unrelated bundle recovery evidence; it is not a universal recovery bypass. `WorkspaceConfig.Save/Mutate` call the same refusal under the config lock. Internal `TrackingRecoveryRequiredException` maps to existing configuration recovery code/exit 4 and existing store recovery refusal semantics; it must not become a malformed-NMP or generic not-found result.

- [ ] Add this failing config regression, plus instance `Save`, static `Save`, `UnsetValue`, enabled-base mutation, and CLI config variants. Capture previous config bytes and cache values in every variant.

```csharp
[Fact]
public void OrdinaryConfigMutationDoesNotConsumeTrackingEvidence()
{
    using var scope = new TestHelpers.StoreScope();
    WorkspaceConfig.SetValue(scope.WorkspaceDir, "before", "kept");
    string journal = Path.Combine(scope.WorkspaceDir, ".scrinia", ".tracking-recovery.json");
    File.WriteAllText(journal, "complete\n");
    Assert.Throws<TrackingRecoveryRequiredException>(() =>
        WorkspaceConfig.SetValue(scope.WorkspaceDir, "after", "blocked"));
    Assert.Equal("complete\n", File.ReadAllText(journal));
    Assert.Null(WorkspaceConfig.Load(scope.WorkspaceDir).GetValue("after"));
}
```

- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter FullyQualifiedName~TrackingAdmissionTests`; expected red: ordinary mutation currently succeeds.
- [ ] Add refusal at the existing protected boundaries, before consulting caches or scope/entity locks. Validate the lease in nested helpers. EnterTracking acquires exclusive workspace admission before configuration lock; replace Task 5's temporary direct acquisition. Keep shared-to-exclusive bundle recovery's release-and-reacquire loop; never upgrade a held shared lease. Recheck tracking evidence after any reacquisition.

```csharp
// In WorkspaceConfig.Save and Mutate, immediately inside config lock:
TrackingRecoveryJournal.ThrowIfPresent(workspaceRoot);
// In the service, before the existing configuration lock:
using WorkspaceLease lease = new WorkspaceAdmission(workspaceRoot, recover: null)
    .EnterTracking(TimeSpan.FromSeconds(5), CancellationToken.None);
// Then acquire configuration lock and call RecoverLocked(workspaceRoot, lease).
```

- [ ] Test persistent store, append, list/search/read (including warmed caches), bundle import/export, skill/agent file operations, index projection, maintenance and explicit recovery with a pending/unreadable tracking journal. All must refuse before authoritative mutation. Test `/temp` operations remain independent. Test simultaneous tracking and bundle evidence: neither recovery route removes the other's evidence. Preserve the existing absent-workspace snapshot semantics.
- [ ] Add a child-process lock-order test: one process holds workspace admission while another attempts tracking, and a config-only writer waits only for config lock. Release barriers deterministically and assert bounded completion, exact state and no deadlock. Avoid sleep-based race assertions; use existing process harness barrier files/handshake patterns.
- [ ] Run tracking tests plus `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter "FullyQualifiedName~WorkspaceAdmission|FullyQualifiedName~Bundle|FullyQualifiedName~FileEntity|FullyQualifiedName~JournaledRestore|FullyQualifiedName~IndexProjection|FullyQualifiedName~MultiMemory"`; then contributor gates. Verify `rtk git diff -- src/Scrinia.Core/IMemoryStore.cs` is empty. Commit `fix: gate persistent access on tracking recovery evidence`.

### Task 7: Require complete NMP header metadata

**Files:** Create `src/Scrinia.Core/Encoding/Nmp2Header.cs` and `tests/Scrinia.Tests/Nmp2HeaderTests.cs`; modify `Nmp2Strategy.cs`, `Nmp2ChunkedEncoder.cs`, existing `Nmp2StrategyTests.cs` and `Nmp2ChunkedEncoderTests.cs`.

**Interfaces:** Internal `readonly record struct Nmp2Header(int OriginalBytes, uint Crc32, int ChunkCount, bool HasChunkMarker)` and `Nmp2Header.Parse(string artifact) -> Nmp2Header`. Existing public `ParseHeader` continues returning `ArtifactMetadata`, now from this strict parser. `IsMultiChunk`, `ParseChunkCount`, `VerifyIntegrity` share it. Invalid persisted input throws `InvalidDataException`; routing prefix recognition remains a family check, not an integrity claim.

- [ ] Add failing malformed-header and tamper tests, starting with the two reproduced bypasses. Use actual artifacts, replacing only their header, so decoding cannot fail for unrelated payload corruption.

```csharp
[Theory]
[InlineData("NMP/2 0B CRC32:00000000 BR+B64")]
[InlineData("NMP/2 3B CRC32:NOTHEX!! BR+B64")]
[InlineData("NMP/2 +3B CRC32:00000000 BR+B64")]
[InlineData("NMP/2 3B BR+B64")]
public void InvalidMetadataNeverDisablesVerification(string header)
{
    string artifact = Nmp2ChunkedEncoder.Encode("abc");
    string changed = header + artifact[artifact.IndexOf('\n')..];
    Assert.Throws<InvalidDataException>(() => Nmp2Strategy.Instance.Decode(changed));
}

[Fact]
public void ValidEmptyArtifactStillDecodes()
{
    Assert.Empty(Nmp2Strategy.Instance.Decode(Nmp2ChunkedEncoder.Encode("")));
}
```

- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter FullyQualifiedName~Nmp2HeaderTests`. Initial red must demonstrate malformed metadata acceptance.
- [ ] Parse only the first logical line, removing exactly its trailing CR when followed by LF. Split on ASCII space with empty entries removed, accepting exactly 4 or 5 tokens in the specified order. Use `NumberStyles.None` and invariant culture for nonnegative length/count, exactly eight ASCII hex characters for CRC, and ordinal token comparisons. Reject BOM, signs, tabs in place of spaces, overflow, extra/misplaced tokens, missing fields and C outside 1..100000. Lowercase hex is accepted; encoder output remains uppercase.

```csharp
Nmp2Header header = Nmp2Header.Parse(artifact);
if (decoded.Length != header.OriginalBytes)
    throw new InvalidDataException("NMP/2 decoded length does not match its header.");
if (System.IO.Hashing.Crc32.HashToUInt32(decoded) != header.Crc32)
    throw new InvalidDataException("NMP/2 CRC32 does not match its header.");
```

- [ ] Expand theories to all grammar boundaries including int overflow, CRC 7/9 digits, unknown encoding, C 0/-1/100001, duplicate C, leading BOM, LF/CRLF and multiple ASCII spaces. Check declared zero with nonempty valid-CRC payload separately from CRC mismatch. Check actual empty CRC, lower-case nonnumeric hex, and metadata-only callers reject malformed headers. Preserve the decompression cap independently of declared length.
- [ ] Update stale comments claiming metadata is optional or `CanDecode` proves CRC. Run NMP header/strategy/chunk tests and contributor gates. Commit `fix: require valid NMP length and checksum metadata`.

### Task 8: Scan chunk structure once and preserve verified append/import behavior

**Files:** Create `src/Scrinia.Core/Encoding/Nmp2BodyScanner.cs`, `tests/Scrinia.Tests/Nmp2BodyScannerTests.cs`; modify strategy/chunk encoder, `src/Scrinia.Core/FileMemoryStore.cs` append derivation, existing append/import/bundle integrity tests selected by `rtk proxy rg -l 'CRC|Crc|tamper|InvalidDataException' tests/Scrinia.Tests -g '*Tests.cs'`. Record the exact selected paths before editing.

**Interfaces:** `Nmp2BodyScanner.Scan(string artifact, Nmp2Header header) -> Nmp2Scan`; `Nmp2Scan` contains `IReadOnlyList<Nmp2Section> Sections` and `long VisitedCharacters`. `Nmp2Section` is an internal readonly record struct `(int Start, int Length, int Pad)`; slices include the exact chunk marker through PAD line ending. Single-chunk body uses one section starting after the header. `ExtractRawChunkSections(string,int)` keeps its existing return type and slices from scan offsets. A chunk read verifies structure and that chunk's decode bound, not the whole-memory CRC; full reads/append predecessors verify all bytes.

- [ ] Add failing structural tests and a deterministic complexity assertion. Include CRLF-only and mixed-line-ending artifacts, reordered/missing/duplicate chunk markers, incorrect count, PAD -1/3/missing/duplicate, content after footer, missing footer, and literal marker prefixes embedded in invalid payload lines. Structural failure must occur without committing an append/import.

```csharp
[Theory]
[InlineData(2)]
[InlineData(1000)]
public void CrLfScanHasBoundedWorkAndPreservesSlices(int count)
{
    string artifact = Nmp2ChunkedEncoder.EncodeChunks(Enumerable.Repeat("x", count).ToArray())
        .Replace("\n", "\r\n", StringComparison.Ordinal);
    Nmp2Scan scan = Nmp2BodyScanner.Scan(artifact, Nmp2Header.Parse(artifact));
    Assert.Equal(count, scan.Sections.Count);
    Assert.InRange(scan.VisitedCharacters, 1, 3L * artifact.Length);
    foreach (Nmp2Section section in scan.Sections)
        Assert.EndsWith("\r\n", artifact.Substring(section.Start, section.Length));
    Assert.Equal(new string('x', count), System.Text.Encoding.UTF8.GetString(Nmp2Strategy.Instance.Decode(artifact)));
}
```

- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter FullyQualifiedName~Nmp2BodyScannerTests`. Initial red is missing scanner or current structural acceptance; complexity assertions count real examined characters, not a counter assigned `artifact.Length` after unmeasured searches.
- [ ] Implement a monotonic line cursor: find the next LF from current offset once, remove a trailing CR only for token comparison, retain original start/end indices, then advance to the next line. Recognize complete line tokens only. State transitions are header -> marker (multi only) -> base64 lines -> PAD -> next marker/footer -> trailing whitespace. Require sequential marker indices and exact declared count. Validate PAD in 0..2 and bound base64/decompression using existing limits. Reject lone CR inside a token and nonwhitespace after `NMP/END`. Do not search the remaining artifact twice for LF versus CRLF.

```csharp
// Scanner cursor core; logical token parsing uses the slice without its line ending.
int start = position;
int newline = artifact.IndexOf('\n', start);
int end = newline < 0 ? artifact.Length : newline;
position = newline < 0 ? artifact.Length : newline + 1;
visitedCharacters += position - start;
int tokenEnd = end > start && artifact[end - 1] == '\r' ? end - 1 : end;
ReadOnlySpan<char> line = artifact.AsSpan(start, tokenEnd - start);
```

- [ ] Route full decode and extracted-section paths through the scanner. Route append's predecessor verification through `DecodeAllChunksVerified` before trusting old length/CRC; preserve exact raw old sections and only encode the new chunk. Update the existing incremental-combine documentation so it does not promise constant-time verification of untrusted predecessors. Remove the old LF-first/CRLF-fallback suffix scans and duplicate permissive PAD parser.
- [ ] Add caller tests for malformed stored predecessor append (unchanged artifact/index/sidecar after failure), plain artifact import, topic/bundle import, CLI and MCP error contracts, valid empty append, independent chunk read with unrelated-chunk CRC mismatch, full read rejecting that same mismatch, and mixed-newline raw-slice preservation. Keep caller-specific error codes established by existing tests; no malformed content is auto-rewritten.
- [ ] Run the NMP, append, CLI/MCP and bundle-integrity tests, then contributor gates. Inspect `IMemoryStore` diff remains empty. Commit `fix: scan NMP structure once before verified mutations`.
