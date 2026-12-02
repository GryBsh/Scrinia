# Review Remediation Implementation Plan

> Historical plan, preserved during repository cleanup on 2026-12-02. The original
> instructions, status statements and unchecked tasks below record the plan at its
> stated date; they are not a current work queue, completion evidence, or authorization
> to execute it. Consult the current release assessment and later implementation history
> before reusing any proposed step.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (- [ ]) syntax for tracking.

**Goal:** Correct all ten October 6 review findings while preserving acknowledged data, public compatibility, and unrelated workspace changes.

**Architecture:** Repair shared persistence boundaries first: fail-closed locks, explicit workspace admission, raw file-entity updates, bounded bundle preparation, and operation-owned recovery. Search eligibility and vector writer coherence have independent subplans. Existing CLI/MCP commands remain the public surface.

**Tech Stack:** C# / .NET 10, xUnit, FluentAssertions, source-generated System.Text.Json, filesystem locks, ZIP, existing durable-file primitives.

**Spec:** [Approved remediation design](../specs/2026-10-06-review-remediation-design.md), commit f628e7ec963427625bd55c301303e36f0f29357b. The user approved this written spec on October 6, then explicitly corrected skill lookup to preserve disk override → embedded built-in. Legacy NMP/2 skill fallback stays removed.

## Global Constraints

- Existing callers and implementers remain supported.
- The broader IMemoryStore split remains deferred.
- Do not add HTTP/REST, remote CLI, shared-memory CRUD, a merge project, new embedding models, or a general plugin protocol.
- Do not rewrite historical plans.
- Do not publish packages or modify unrelated uncommitted work.
- Only read responses are truncated for display. No durable mutation consumes McpResponse.Content.
- Permission errors propagate; an existing lock file never permits returning an unlocked success object.
- New JSON types use source generation. Keep public MCP helper methods internal/private.
- Current CLI exit conventions remain unchanged.
- The configuration key, default K=200, and supported range 1–1,000 remain unchanged.
- All shell commands use rtk. Run commands in the execution checkout, not in a production memory workspace.
- Preserve ordinary persisted identity spelling; this repair does not add leading slashes or change case for existing flat-name JSON responses.

## Review Focus

1. A first write into an absent .scrinia directory must acquire a real lock; an absent-root read must capture an empty snapshot, not continue into newly created live files. Tasks 1 and 4.
2. An already-open process and a child task inheriting ExecutionContext must obey new recovery evidence and must not inherit authority to skip locking. Tasks 1 and 4.
3. Unicode/case-alias paths, empty-versus-missing files, and a final invalid journal payload must never cause partial replay. Task 3.
4. A commit decision or export replacement can move successfully before directory synchronization throws; preserve the proven result or recovery evidence. Tasks 3, 4, and 6.
5. A sidecar-only destination reserves its file entity; a built-in skill appended beyond the response cap becomes one complete disk override. Tasks 4 and 5.

## Workstreams and execution order

This document is the persistence plan and integration owner. Read the two independent subplans too:

- [Search eligibility](2026-10-06-review-remediation-search.md).
- [Vector coherence](2026-10-06-review-remediation-vectors.md).

Execute persistence Tasks 1–6 in order. Search can run after the execution baseline is established. Vectors depend on Task 1's fail-closed FileLock and subprocess harness. Do not run concurrent editors of FileMemoryStore.cs; land the persistence changes before search edits its forwarding members, or serialize those edits explicitly. Run Task 7 only after all three plans are complete.

| Finding | Implementation owner |
|---|---|
| 1, truncated skill/agent append | Task 5 |
| 2, unrelated writes lost during bundle rollback | Tasks 1 and 4 |
| 3, denied locks return success | Task 1 |
| 4, destructive recovery before validation | Tasks 3 and 4 |
| 5, export removes previous backup | Task 6 |
| 6, file-entity overwrite/count errors | Tasks 4 and 6 |
| 7, vector lost updates | Vector subplan |
| 8, filters after candidate limit | Search subplan |
| 9, reserved JSON writes fail after commit | Task 5 |
| 10, unbounded archive JSON | Task 2 |

## Execution baseline

Perform this preparation as part of Task 1, after the user approves the plan and selects execution.

- [ ] Invoke using-git-worktrees. Inspect attached worktrees and current git status; no suitable worktree was attached when this plan was authored.
- [ ] Record the then-current HEAD and a path/hash inventory of tracked and untracked changes. Preserve the existing CLI help changes, Nmp2Strategy changes, and all retired merge artifacts. Do not stash, delete, reset, or commit them as remediation work.
- [ ] Create a managed execution worktree at that exact HEAD, using the codex/ branch prefix. Do not start at the remote default. Apply a binary patch of the reviewed tracked working changes and copy only active untracked inputs needed by those changes, currently tests/Scrinia.Tests/CliHelpTextTests.cs. Record these as pre-existing baseline content, not task deliverables.
- [ ] Exclude the untracked src/Scrinia.Merge/ and tests/Scrinia.Merge.Tests/ trees and the six untracked MergeConfigRoundTripTests, MetaMergeSymmetricParityTests, ReconcileConflictCopyTests, ReconcileDurableFormatTests, ReconcileMetaProvenanceTests, and ReconcileScanTests files from the execution tree. Leave their originals untouched.
- [ ] Snapshot the resulting baseline bytes outside the tracked tree. For files already dirty, stage only remediation changes relative to that snapshot. If a hunk overlaps baseline work, inspect its staged form manually; do not blanket-add the file. Unrelated changes must not appear in a task commit.
- [ ] Run rtk dotnet build Scrinia.sln and rtk dotnet test Scrinia.sln. Record baseline failures and counts. The original dirty checkout failed compilation on retired merge namespaces; a test filter cannot repair compilation.

The worktree contains the intended integrated verification tree. At delivery, report its path and commits; do not silently overwrite the original checkout or claim it is clean. The plans remain planning artifacts and need not be committed.

## File structure and ownership

| Files | Responsibility |
|---|---|
| Core/FileLock.cs; new Core/WorkspaceAdmission.cs, WorkspaceLease.cs | OS exclusion, cancellation, explicit workspace ownership |
| new Core/Bundles/BundleReadLimits.cs, BundleReadBudget.cs | Archive and journal admission budgets |
| new Core/Bundles/BundleRestoreJournal.cs, BundleRestoreJournalCodec.cs | Versioned bounded evidence and validation |
| new Core/Bundles/BundleRestoreCoordinator.cs | Prepare, apply, commit, rollback, recover |
| Core/DurableFile.cs | Durable evidence deletion using existing platform synchronization |
| Core/FileMemoryStore.cs; related partials and FileEntityTransactionCoordinator.cs | Entry-point admission and lock-held leaf adapters |
| Core/Bundles/BundleFormatService.cs; new BundleExportPublisher.cs | Bounded parsing, truthful results, owned export publication |
| Mcp/MemoryTools.Skills.cs, MemoryTools.Agent.cs, ReservedPathDispatcher.cs, McpResponse.cs | Raw content mutation and persisted response identity |
| new tests/Scrinia.TestProcess/; TestDoubles/TestProcessRunner.cs | Real subprocess locking/recovery/vector probes |
| Focused test files named in each task | Public-path regressions and failure matrices |

Core/ and Mcp/ above mean src/Scrinia.Core/ and src/Scrinia.Mcp/. Exact paths follow.

---

### Task 1: Fail-closed locking and explicit workspace admission

**Files**
- Modify: src/Scrinia.Core/FileLock.cs.
- Create: src/Scrinia.Core/WorkspaceAdmission.cs, src/Scrinia.Core/WorkspaceLease.cs.
- Create: tests/Scrinia.Tests/WorkspaceAdmissionTests.cs, tests/Scrinia.Tests/FileLockPermissionTests.cs.
- Create: tests/Scrinia.TestProcess/Scrinia.TestProcess.csproj, Program.cs, TestProcessProtocol.cs, AdmissionCommands.cs.
- Create: tests/Scrinia.TestDoubles/TestProcessRunner.cs.
- Modify: tests/Scrinia.Tests/Scrinia.Tests.csproj, Scrinia.sln; Core project InternalsVisibleTo for the test executable if needed.

**Interfaces**
- Consumes existing FileLock.AcquireExclusive(string, TimeSpan, CancellationToken, ILogger?).
- Produces the internal shared overload and explicit admission contract below. Constructor recovery callback is optional for primitive tests; production callers in Task 4 always supply the same validated recovery adapter.

~~~csharp
internal static FileLock AcquireShared(
    string lockPath, TimeSpan timeout, CancellationToken cancellationToken,
    ILogger? logger = null);

// WorkspaceAdmission is internal sealed; each instance binds a canonical root.
internal WorkspaceAdmission(string workspaceRoot,
    Action<WorkspaceLease, CancellationToken>? recover);
internal WorkspaceLease EnterRead(TimeSpan timeout, CancellationToken ct);
internal WorkspaceLease EnterMutation(TimeSpan timeout, CancellationToken ct);
internal WorkspaceLease EnterRestore(TimeSpan timeout, CancellationToken ct);

// WorkspaceLease is internal sealed and IDisposable.
internal string WorkspaceRoot { get; }
internal bool IsExclusive { get; }
internal bool CapturedAbsentWorkspace { get; }
internal bool RecoveryPerformed { get; }
internal void AssertValid(string workspaceRoot, bool requireExclusive = false);
~~~

- [ ] **Step 1: Pin denied acquisition and first-write exclusion.** Add the first existing-API regression and run Step 2 before adding tests that refer to new admission types. Then add the shown primitive test and SharedMutationsBlockRestore, AbsentReadCapturesEmpty, CancelledSharedWaitReleasesOwnership, and DisposedOrForeignLeaseIsRejected while implementing Step 3.

~~~csharp
[Fact]
public void ReadOnlyLockCannotAdmitAnExclusiveWriter()
{
    if (!OperatingSystem.IsWindows()) return;
    using var scope = new TestHelpers.StoreScope();
    string path = Path.Combine(scope.TempDir, "review.lock");
    File.WriteAllText(path, "");
    File.SetAttributes(path, FileAttributes.ReadOnly);
    try
    {
        Action acquire = () =>
        {
            using var held = FileLock.AcquireExclusive(
                path, TimeSpan.FromMilliseconds(100));
        };
        acquire.Should().Throw<UnauthorizedAccessException>();
    }
    finally { File.SetAttributes(path, FileAttributes.Normal); }
}

[Fact]
public void RestoreBlocksFirstMutation()
{
    using var scope = new TestHelpers.StoreScope(createStoreDir: false);
    var admission = new WorkspaceAdmission(scope.WorkspaceDir, recover: null);
    using var held = admission.EnterRestore(TimeSpan.FromSeconds(1), default);
    Action acquire = () =>
    {
        using var writer = admission.EnterMutation(
            TimeSpan.FromMilliseconds(100), default);
    };
    acquire.Should().Throw<FileLockTimeoutException>();
}
~~~

- [ ] **Step 2: Run the permission regression before implementation.**

~~~powershell
rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~FileLockPermissionTests"
~~~

Expected: denied-lock assertion fails on the reviewed implementation. Record the actual failure; a compilation error does not prove the bug.

- [ ] **Step 3: Implement acquisition and ownership.** Remove UnauthorizedAccessException's no-op success branch. The new shared overload uses existing retry classification and cancellation logic. Mutations/restores create the lock directory before acquiring the real .bundle-restore.lock; reads of a proven missing directory return CapturedAbsentWorkspace and may not inspect live persistent paths afterward. Use a probe that distinguishes missing from access denied; Directory.Exists alone can conceal denied access as absence. Disposal is idempotent and AssertValid rejects wrong-root, disposed, or insufficient leases.

~~~csharp
// The order is part of the contract, not just an optimization.
Directory.CreateDirectory(Path.Combine(workspaceRoot, ".scrinia"));
FileLock held = FileLock.AcquireShared(lockPath, timeout, ct);
// Wrap held in a WorkspaceLease. No AsyncLocal depth confers ownership.
~~~

After shared acquisition, test for the journal. When present, release shared, acquire exclusive, recheck and invoke recover, release exclusive, then retry shared. A single deadline covers the entire retry/recovery loop. Return RecoveryPerformed on the resulting lease. EnterRestore acquires exclusive directly. The callback may use private lease-taking helpers, never reenter public admission. Defer production wiring until Task 4.

- [ ] **Step 4: Add the shared subprocess harness and real-process admission test.** The project is net10.0 OutputType Exe with Core/Mcp references only; namespace Scrinia.TestProcess; no package or production CLI command. Program.DispatchAsync(string[] args) returns Task<int> and passes args[1..] to each verb handler. Protocol helpers are internal static Task WriteEventAsync(string eventName) and Task WaitForContinueAsync(CancellationToken ct). Write one JSON object per flushed stdout line; diagnostics go to stderr. Only continue is a valid control line.

~~~csharp
// TestProcessRunner is public sealed and IAsyncDisposable in Scrinia.TestDoubles.
public static Task<TestProcessRunner> StartAsync(string[] args, CancellationToken ct);
public Task ReadEventAsync(string expected, CancellationToken ct);
public Task SendAsync(string command, CancellationToken ct);
public Task<int> WaitForExitAsync(CancellationToken ct);
public ValueTask DisposeAsync();

// AdmissionCommands.RunAsync(string[] args), mode: admission hold <workspace>.
if (args.Length != 2 || args[0] != "hold") return 1;
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var admission = new WorkspaceAdmission(args[1], recover: null);
using var held = admission.EnterRestore(TimeSpan.FromSeconds(10), deadline.Token);
await TestProcessProtocol.WriteEventAsync("ready");
await TestProcessProtocol.WaitForContinueAsync(deadline.Token);
await TestProcessProtocol.WriteEventAsync("completed");
return 0;
~~~

Runner uses ProcessStartInfo.ArgumentList, UseShellExecute=false, CreateNoWindow=true, redirected streams, and dotnet plus the absolute harness DLL path. Locate the built DLL from the test output configuration and RepoPaths; add a ReferenceOutputAssembly=false project reference so dotnet test builds it. Drain stderr continuously, reject unexpected/EOF events with captured diagnostics, enforce 30-second linked deadlines, and kill/reap only the child on timeout/disposal. Add the harness to Scrinia.sln. Do not invoke build once per test.

~~~csharp
[Fact]
public async Task SeparateProcessRestoreExcludesMutation()
{
    using var scope = new TestHelpers.StoreScope(createStoreDir: false);
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var child = await TestProcessRunner.StartAsync(
        ["admission", "hold", scope.WorkspaceDir], deadline.Token);
    await child.ReadEventAsync("ready", deadline.Token);
    var admission = new WorkspaceAdmission(scope.WorkspaceDir, recover: null);
    Action acquire = () =>
    {
        using var writer = admission.EnterMutation(
            TimeSpan.FromMilliseconds(100), deadline.Token);
    };
    acquire.Should().Throw<FileLockTimeoutException>();
    await child.SendAsync("continue", deadline.Token);
    await child.ReadEventAsync("completed", deadline.Token);
    (await child.WaitForExitAsync(deadline.Token)).Should().Be(0);
    using var released = admission.EnterMutation(TimeSpan.FromSeconds(1), default);
}
~~~

- [ ] **Step 5: Run focused tests and commit only Task 1 changes.**

~~~powershell
rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~FileLock|FullyQualifiedName~WorkspaceAdmission"
rtk git diff --check
~~~

Expected: all selected tests pass; no unlocked permission fallback; child exits cleanly. Stage only owned changes following the baseline rules. Commit: fix: fail closed on locks and add explicit workspace admission.

### Task 2: Bound every archive read before parsing or allocation

**Files**
- Create: src/Scrinia.Core/Bundles/BundleReadLimits.cs, BundleReadBudget.cs.
- Modify: src/Scrinia.Core/Bundles/BundleFormatService.cs.
- Test: tests/Scrinia.Tests/BundleReadBudgetTests.cs; existing BundleDecompressionBombTests.cs, BundleStrictValidationTests.cs, BundleInterfaceRestoreTests.cs.

**Interfaces**
- Preserve public ImportTopicsFromZip and ImportTopicsFromZipAsync tuple signatures.
- New internal BundleReadLimits record has init-only properties shown below and static Default.
- New BundleReadBudget(BundleReadLimits limits) owns distinct-entry accounting. Its Read(ZipArchiveEntry entry, long memberLimit) returns byte[]; AdmitArchive(ZipArchive zip) checks entry declarations/count/duplicates before any read.
- Add an internal Task<(int TopicCount, int EntryCount, List<string> Names)> ImportTopicsFromZipAsync(ZipArchive zip, IMemoryStore store, string[]? filterTopics, bool overwrite, BundleReadLimits limits, CancellationToken ct). Public wrappers pass Default. Task 6 projects this implementation through the richer result without changing those public wrappers.

~~~csharp
internal sealed record BundleReadLimits
{
    internal long CompressedFileBytes { get; init; } = 256L * 1024 * 1024;
    internal int ZipEntries { get; init; } = 4096;
    internal int LogicalEntities { get; init; } = 1000;
    internal long JsonBytes { get; init; } = 16L * 1024 * 1024;
    internal long BodyBytes { get; init; } = 96L * 1024 * 1024;
    internal long ExpandedBytes { get; init; } = 128L * 1024 * 1024;
    internal long PriorBytes { get; init; } = 128L * 1024 * 1024;
    internal int JournalMembers { get; init; } = 2000;
    internal static BundleReadLimits Default { get; } = new();
}
~~~

- [ ] **Step 1: Add the public oversized-manifest regression first.** This uses existing APIs and should fail by accepting a valid but oversized manifest before the repair.

~~~csharp
[Fact]
public async Task OversizedManifestIsRejectedBeforeRestore()
{
    using var scope = new TestHelpers.StoreScope();
    using var bytes = new MemoryStream();
    using (var writer = new ZipArchive(bytes, ZipArchiveMode.Create, true))
    using (var output = new StreamWriter(writer.CreateEntry("manifest.json").Open()))
    {
        output.Write(new string(' ', 16 * 1024 * 1024));
        output.Write("""{"version":2,"topics":[],"totalEntries":0}""");
    }
    bytes.Position = 0;
    using var zip = new ZipArchive(bytes, ZipArchiveMode.Read);
    Func<Task> import = () => BundleFormatService.ImportTopicsFromZipAsync(
        zip, TestHelpers.Store, null, false);
    await import.Should().ThrowAsync<BundleValidationException>();
    File.Exists(Path.Combine(scope.WorkspaceDir, ".scrinia",
        ".bundle-restore-journal.json")).Should().BeFalse();
}
~~~

Run that test in Step 2 before adding new-type tests. During Step 3 add the small-limit budget test below and the rest of the boundary matrix.

~~~csharp
[Fact]
public void AggregateBudgetRejectsManySmallEntries()
{
    using var bytes = new MemoryStream();
    using (var writer = new ZipArchive(bytes, ZipArchiveMode.Create, true))
    {
        foreach (string name in new[] { "a.json", "b.json" })
        {
            using var output = writer.CreateEntry(name).Open();
            output.Write("12345"u8);
        }
    }
    bytes.Position = 0;
    using var zip = new ZipArchive(bytes, ZipArchiveMode.Read);
    var budget = new BundleReadBudget(BundleReadLimits.Default with
        { JsonBytes = 8, ExpandedBytes = 9 });
    Action admit = () => budget.AdmitArchive(zip);
    admit.Should().Throw<BundleValidationException>();
}
~~~

Also create public import cases with oversized manifest, index, and metadata JSON, and a file-entity body at/over its cap. Put an invalid declared member in an unselected topic and assert INVALID_BUNDLE with no journal/live mutation. Test repeated access to the same physical member consumes its bytes once, duplicate/case-colliding ZIP names refuse, entry count includes unused entries, arithmetic overflow refuses, and lower-than-declared stream length refuses where the ZIP API exposes it.

- [ ] **Step 2: Run the public oversized-JSON case on the existing parser, capture its incorrect acceptance, then add the budget.**

~~~powershell
rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~OversizedManifestIsRejectedBeforeRestore"
~~~

- [ ] **Step 3: Implement the bounded reader and replace every import ReadToEnd path.**

~~~csharp
// Inside Read, after declaration and aggregate admission:
using Stream source = entry.Open();
using var target = new MemoryStream();
byte[] buffer = new byte[81920];
long actual = 0;
int count;
while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
{
    actual = checked(actual + count);
    if (actual > memberLimit || actual > entry.Length)
        throw new BundleValidationException("Bundle member exceeds its admitted size.");
    target.Write(buffer, 0, count);
}
if (actual != entry.Length)
    throw new BundleValidationException("Bundle member length does not match its declaration.");
// Check remaining actual aggregate bytes, cache the admitted result by physical entry,
// and return target.ToArray(). Never preallocate entry.Length or maximum budget.
~~~

AdmitArchive sums declared expanded lengths with checked arithmetic over all physical entries; this bounds unused entries too. Read verifies actual length before parsing. Enforce the logical entity total after parsing bounded indices and before restore. Check compressed file length in path-based import before opening ZIP; caller-created ZipArchive still receives importer-side checks. Keep NMP/2 decoded limits and all current semantic validation.

- [ ] **Step 4: Run all bundle parsing/round-trip tests, then commit.**

~~~powershell
rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~BundleReadBudgetTests|FullyQualifiedName~BundleDecompressionBombTests|FullyQualifiedName~BundleStrictValidationTests|FullyQualifiedName~BundleInterfaceRestoreTests|FullyQualifiedName~BundleRoundTripTotalityTests"
~~~

Expected: admitted bundles remain compatible; refusal precedes journal publication. Commit: fix: bound all bundle archive reads.

### Task 3: Versioned owned recovery evidence and durable terminal cleanup

**Files**
- Create: src/Scrinia.Core/Bundles/BundleRestoreJournal.cs, BundleRestoreJournalCodec.cs.
- Modify: src/Scrinia.Core/DurableFile.cs, src/Scrinia.Core/Formats/DurableFormats.cs.
- Test: tests/Scrinia.Tests/BundleRestoreJournalTests.cs, DurableFileDirectorySyncTests.cs, Formats/DurableFormatsRegistryTests.cs; update existing format-count assertions found with rg.

**Interfaces**
- Produces the following internal records and codec. Namespace Scrinia.Core.Bundles; source generation lives beside the DTOs.
- DurableFile.DeleteAndSync(string path) is internal. Add a separate internal DurableDeletePhase enum (BeforeDelete, AfterDelete, BeforeDirSync, AfterDirSync) and AsyncLocal-backed DeleteFailureInjector, rather than changing the public durable-write error vocabulary.

~~~csharp
internal sealed record BundleJournalMember(
    string RelativePath, string Kind, bool BeforeExists, byte[]? BeforeBytes,
    string? BeforeSha256, bool AfterExists, string? AfterSha256);
internal sealed record BundleRestoreJournal(
    string Format, int Version, string OperationId, string WorkspaceBinding,
    string State, BundleJournalMember[] Members, string ManifestSha256);

// All methods below belong to internal static BundleRestoreJournalCodec.
internal static BundleRestoreJournal ReadValidated(
    string journalPath, string workspaceRoot, BundleReadLimits limits);
internal static byte[] SerializeValidated(
    BundleRestoreJournal journal, string workspaceRoot, BundleReadLimits limits);
internal static void PreflightCurrentState(
    BundleRestoreJournal journal, string workspaceRoot, CancellationToken ct);
internal static BundleRestoreJournal CreatePrepared(
    string operationId, string workspaceRoot, BundleJournalMember[] members,
    BundleReadLimits limits);
~~~

- [ ] **Step 1: Write journal round-trip, final-member rejection, and absence-state tests.**

~~~csharp
[Fact]
public void InvalidLastPayloadRefusesBeforeAnyReplay()
{
    using var scope = new TestHelpers.StoreScope();
    string path = Path.Combine(scope.WorkspaceDir, ".scrinia", ".bundle-restore-journal.json");
    string sentinel = Path.Combine(scope.WorkspaceDir, ".scrinia", "sentinel.txt");
    File.WriteAllText(sentinel, "keep");
    File.WriteAllText(path,
        """{"format":"bundle-restore-journal","version":1,"state":"prepared","members":[{"beforeBytes":"!!!"}]}""");
    byte[] evidence = File.ReadAllBytes(path);
    Action read = () => BundleRestoreJournalCodec.ReadValidated(
        path, scope.WorkspaceDir, BundleReadLimits.Default);
    read.Should().Throw<BundleImportException>()
        .Where(e => e.Failure == BundleImportFailure.RecoveryRequired);
    File.ReadAllText(sentinel).Should().Be("keep");
    File.ReadAllBytes(path).Should().Equal(evidence);
}
~~~

Use CreatePrepared for valid fixtures, then change exactly one property per invalid case: version absent/newer, operation ID blank/oversized, lifecycle unknown, workspace mismatch, final payload Base64 invalid, before hash wrong, manifest hash wrong, duplicate/case alias, traversal, reparse/symlink escape, config.json target, missing payload for BeforeExists, payload on absent member, excessive members/prior bytes/path length. For preflight, create a valid member, write an unrecorded third-state file, and assert refusal preserves every member. Missing and empty are distinct.

- [ ] **Step 2: Implement serialization, bounded validation, and physical-path authorization.**

~~~csharp
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BundleRestoreJournal))]
[JsonSerializable(typeof(BundleJournalMember[]))]
internal partial class BundleRecoveryJsonContext : JsonSerializerContext;

// Register in DurableFormats and its All collection.
// new("bundle-restore-journal", Current: 1, AbsentMeans: null,
//     FormatDisposition.Refuse, FormatDisposition.Refuse)
~~~

Use byte[] JSON serialization for Base64 payloads. Inspect required keys before accepting deserialization defaults. Sort canonical members ordinally for manifest hashing; hash the source-generated compact member-array bytes, including explicit existence flags and both hashes. Restrict Kind to memory-body, memory-meta, skill-body, skill-meta, agent-body, agent-meta. Authorize through existing path routing and containment utilities, including regular-file/reparse checks; containment alone cannot authorize exports, locks, config, caches, or journals. Validate every member before returning.

Read no more than the computed cap:
4 * ceil(PriorBytes / 3) + JournalMembers * (6 * 4096 + 1024) + 4096.
Maximum relative-path UTF-8 length is 4096, operation ID 64, hashes and workspace binding exactly 64 lowercase hex characters. Workspace binding hashes the canonical root. Check serializer output against the same cap; independent padding and JSON escaping must fit the documented allowances. Prepared current members may equal before or after; committed must equal after; rolled-back must equal before.

- [ ] **Step 3: Add durable deletion with explicit phase tests.**

~~~csharp
// Inside DurableFile.DeleteAndSync; invoke the deletion fault injector at each phase.
File.Delete(path);
SyncDirectory(path);
// SyncDirectory takes a destination FILE path and computes its parent.
~~~

For each deletion phase, inject once and assert observable file existence, error, and directory-sync attempt. Never pretend an AfterDelete failure means the file still exists. Remove only the supplied evidence file, never its directory. Reuse existing Windows/Unix directory durability policy.

- [ ] **Step 4: Run codec, deletion, and registry tests and commit.**

~~~powershell
rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~BundleRestoreJournalTests|FullyQualifiedName~DurableFileDirectorySyncTests|FullyQualifiedName~DurableFormatsRegistryTests|FullyQualifiedName~FormatVersionTests"
~~~

Expected: malformed evidence has zero replay effects; unknown/legacy evidence remains intact; no source-generation warnings. Commit: feat: add bounded owned bundle recovery evidence.

### Task 4: Integrate bundle transactions and admission at every authoritative boundary

**Files**
- Create: src/Scrinia.Core/Bundles/BundleRestoreCoordinator.cs.
- Modify: src/Scrinia.Core/FileMemoryStore.cs, RestoreJournal.cs, FileEntityTransactionCoordinator.cs, WorkspaceAdmission.cs.
- Modify relevant entry-owning partials/services discovered by the inventory below, including ListingService.cs, TopicDiscoveryService.cs, and the existing maintenance/multi-memory/recovery entry points.
- Test: tests/Scrinia.Tests/BundleAtomicRestoreTests.cs; create BundleAdmissionTests.cs, BundleRecoveryOwnershipTests.cs.
- Modify: tests/Scrinia.TestProcess/AdmissionCommands.cs.

**Interfaces**
- Keep RestoreBundleAsync(BundleRestorePlan, CancellationToken) and all BundleRestoreContracts public types.
- Coordinator constructor: BundleRestoreCoordinator(FileMemoryStore store, WorkspaceAdmission admission, BundleReadLimits limits).
- Coordinator instance Task<BundleRestoreResult> ExecuteAsync(BundleRestorePlan plan, CancellationToken ct).
- Coordinator static void RecoverUnderLease(WorkspaceLease lease, BundleReadLimits limits, CancellationToken ct), used by every production admission owner. It performs raw-file recovery without opening another public store.
- FileMemoryStore internal Task<T> WithExclusiveScopeAdmissionAsync<T>(WorkspaceLease lease, string scope, TimeSpan timeout, Func<Task<T>> action, CancellationToken ct, bool recoverPending = true).
- Internal frozen member record: BundlePreparedMember(BundleJournalMember Evidence, byte[]? AfterBytes).
- Internal frozen plan record: BundlePreparedPlan(BundlePreparedMember[] Members, int TopicCount, int EntryCount, int FileEntityCount). The private builder returns this record and must finish before publication.

- [ ] **Step 1: Pin legacy recovery refusal and operation-owned rollback.**

~~~csharp
[Fact]
public async Task LegacyJournalCannotDeleteUnrelatedData()
{
    using var scope = new TestHelpers.StoreScope();
    string root = Path.Combine(scope.WorkspaceDir, ".scrinia");
    string sentinel = Path.Combine(root, "unrelated.txt");
    string journal = Path.Combine(root, ".bundle-restore-journal.json");
    File.WriteAllText(sentinel, "keep");
    File.WriteAllText(journal,
        """{"format":"scrinia.bundle-restore","state":"prepared","files":[{"relativePath":"skills/broken.md","existed":true,"contentBase64":"!!!"}]}""");
    using var store = new FileMemoryStore(scope.WorkspaceDir);
    File.ReadAllText(sentinel).Should().Be("keep");
    File.Exists(journal).Should().BeTrue();
    Func<Task> restore = () => store.RestoreBundleAsync(new([], [], true));
    await restore.Should().ThrowAsync<BundleImportException>()
        .Where(e => e.Failure == BundleImportFailure.RecoveryRequired);
}

[Fact]
public async Task SidecarOnlyDestinationReservesThePair()
{
    using var scope = new TestHelpers.StoreScope();
    using var store = new FileMemoryStore(scope.WorkspaceDir);
    string dir = PathRouter.ToFileEntityDir("skill", scope.WorkspaceDir);
    Directory.CreateDirectory(dir);
    string meta = Path.Combine(dir, "planner.meta.json");
    File.WriteAllText(meta, "{}");
    var result = await store.RestoreBundleAsync(new(
        [], [new("skill", "planner.md", "new prompt"u8.ToArray(), null)], false));
    result.FileEntityCount.Should().Be(0);
    File.Exists(Path.Combine(dir, "planner.md")).Should().BeFalse();
    File.ReadAllText(meta).Should().Be("{}");
}
~~~

Run these against the reviewed paths before changing them. Use the existing RestoreJournalFailureInjector for a deterministic pause after prepare. Start a second store's public write, then release the import with a one-shot fault. Assert the writer's successful content survives. Repeat for append-to-existing, append-create, delete, direct MCP skill/agent writes, and reads. Use the process harness for store/read/append commands with ready/entered/completed events; a bounded lock timeout proves exclusion, not a scheduler sleep.

- [ ] **Step 2: Inventory and wire entry ownership.** Record the mapping in the task report. Cover every listed family, not only current lock helper callers:

| Entry family | Required integration |
|---|---|
| StoreAsync, StoreWithTransactionResultAsync, WriteAsync, AppendAsync | Admission before prior-state materialization; explicit leaf calls |
| DeleteAsync, Remove, DeleteArtifact | One outer lease for compound delete |
| TryUpdateEntry, SaveIndex, Upsert, PersistMigratedEntry | Metadata and forward-fill paths acquire/reuse a lease |
| WriteArtifactAsync, ArchiveVersion | No operation-ID or ambient-depth bypass |
| ImportTopicEntries, ExecuteMultiMemoryAsync | Scope transactions stay within shared workspace admission |
| ExecuteMaintenanceScopeAsync, RecoverAppendAsync | Admission before recovery or authoritative cleanup |
| FileEntityTransactionCoordinator.ExecuteAsync | Direct MCP callers are covered |
| ReadAsync, ReadArtifactAsync, LoadIndex, ListScoped, AnyScoped, ListTopicArtifacts | Snapshot under one read admission |
| Candidate selection, facts materialization, topic discovery and scope resolution | Admit once around authoritative snapshot, release before scoring |
| MemoriesRoot, GetStoreDirForScope, FindArtifactPath | First-touch StoreLayoutMigration runs only under mutation admission |
| LoadIndexUnsafe attribute forward-fill | Never mutate during an unowned read |

Remove _workspaceMutationDepth and private ambient bypasses. Public entry points acquire; private lock-held variants take WorkspaceLease and AssertValid. Existing public methods keep signatures. A missing-workspace read returns an empty persistent snapshot, preserving built-in skills and ephemeral results. Before taking scope/index locks, escalate any needed recovery/migration by releasing read admission and reacquiring mutation/restore admission, then recheck. Do not upgrade in place.

Instantiate production admission with the same callback:

~~~csharp
var admission = new WorkspaceAdmission(workspaceRoot,
    (lease, ct) => BundleRestoreCoordinator.RecoverUnderLease(
        lease, BundleReadLimits.Default, ct));
~~~

If RecoveryPerformed is true, invalidate the instance's authoritative index/topic/fact projections before serving the snapshot. Use existing fingerprint checks for other-process changes. Existing embedding event work runs after commit and outside the workspace lease. Bundle recovery errors must map to BUNDLE_RECOVERY_REQUIRED across both CLI and MCP persistent operations; diagnostics and ephemeral-only operations remain available.

- [ ] **Step 3: Prepare only owned members and apply without nested redo journals.** Reuse mapping from BuildRestorePayloadsUnsafe and SerializeSidecar, but do not call ImportTopicEntriesCore/ApplyPreparedJournalUnsafe inside the bundle. Resolve scope and entity locks in canonical order. Recover existing scope/entity evidence first. Freeze mapped addresses, ArtifactKey, timestamps, sidecar bytes, before states, and after hashes exactly once.

~~~csharp
// Coordinator control flow; all called methods are private coordinator methods.
using var lease = admission.EnterRestore(timeout, ct);
BundlePreparedPlan prepared = PrepareMembersUnderLease(plan, lease, ct);
BundlePreparedMember[] members = prepared.Members;
BundleRestoreJournal journal = BundleRestoreJournalCodec.CreatePrepared(
    operationId, lease.WorkspaceRoot,
    members.Select(m => m.Evidence).ToArray(), limits);
WriteJournal(journal);                  // durable prepared evidence
ApplyMembersUnderLease(members, lease, ct);
VerifyAfterStates(journal, lease, ct);
// Set decisionAttempted before entering the durable write, not after it returns.
decisionAttempted = true;
WriteJournal(journal with { State = "committed" });
commitProven = true;
CleanupTerminalEvidence(journalPath);    // failure cannot trigger rollback
~~~

Define the named private methods in BundleRestoreCoordinator; their inputs are the records above, output void except PrepareMembersUnderLease, which returns BundlePreparedPlan. timeout and operationId are coordinator-local values; use the existing restore timeout and Guid.NewGuid().ToString("N"). Return the prepared plan's counts in the existing BundleRestoreResult.

For overwrite=false, either body or sidecar skips the entire pair. For true, missing incoming metadata means explicit deletion of the old sidecar. No incidental archive pruning, scope-wide sidecar rewrite, migration, or auxiliary redo evidence is allowed. If an authoritative auxiliary file really must change, include it in the manifest and budgets. Existing standalone imports retain their recovery behavior.

- [ ] **Step 4: Implement the decision matrix and owned recovery.**

| Condition | Behavior |
|---|---|
| Archive/plan validation fails before prepare | INVALID_BUNDLE; no authoritative mutation |
| Prior-state budget exceeded | BUNDLE_IMPORT_FAILED with capacity detail; no journal |
| Apply/verify fails before decision attempt | Full preflight, restore only owned prior states, verify, durably mark rolled-back, delete/sync evidence; BUNDLE_IMPORT_FAILED |
| Rollback/preflight/terminal write cannot be proven | Retain available evidence; BUNDLE_RECOVERY_REQUIRED |
| Commit decision write throws | Do not compensate; retain available evidence; BUNDLE_RECOVERY_REQUIRED |
| Durable commit proven, cleanup fails | Return Committed with real counts; diagnostic; retained evidence blocks later persistent operations until cleanup succeeds |
| Prepared recovery | Validate all, preflight all, roll back owned members, mark rolled-back, clean |
| Committed recovery | Verify all after states; cleanup only |
| Rolled-back recovery | Verify all before states; cleanup only |
| Unknown/legacy/invalid/third-state evidence | Zero replay mutation; retained evidence; BUNDLE_RECOVERY_REQUIRED |

Rollback ignores the original cancelled token once mutations need compensation; use bounded recovery time and report RecoveryRequired on inability to finish. Do not delete missing-from-snapshot files or directories. Invalidate caches after any partial mutation, even on refusal/rollback failure. Preserve useful existing fault seams and add internal AsyncLocal bundle fault points at before/after member, before/after commit decision, before/after rollback decision, and cleanup.

- [ ] **Step 5: Exercise the full matrix, then commit.** Replace the obsolete CleanupFailureRollsBackAndReportsTheFailure expectation with terminal-decision cases. Replace old unversioned cold-start replay expectations with refusal; add valid new prepared/terminal fixtures. Add already-open-process detection and Task.Run child-flow tests. Test complete/partial pairs, zero-byte bodies, body-only incoming overwrite, prior bytes at cap, concurrent successful store after failed import, and unrelated config/export/vector/sentinel preservation.

~~~powershell
rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~Bundle|FullyQualifiedName~WorkspaceAdmission|FullyQualifiedName~FileEntityTransaction|FullyQualifiedName~MultiMemory|FullyQualifiedName~Maintenance|FullyQualifiedName~StoreBoundary"
~~~

Expected: deterministic passing matrix, no data-loss reproduction, no deadlock. Commit: fix: isolate bundle restore and recover only owned members.

### Task 5: Append complete reserved content and return persisted identity

**Files**
- Modify: src/Scrinia.Core/FileEntityTransactionCoordinator.cs, WholeMemoryTransaction.cs.
- Create: src/Scrinia.Mcp/RawFileEntityContent.cs.
- Modify: src/Scrinia.Mcp/MemoryTools.Skills.cs, MemoryTools.Agent.cs, ReservedPathDispatcher.cs, MemoryTools.Core.cs, McpResponse.cs.
- Modify src/Scrinia/Commands/ScriniaCommands.Memory.cs only if response handling needs adjustment; preserve existing user help edits.
- Test: tests/Scrinia.Tests/ReservedAppendIntegrityTests.cs; existing AgentFileEntityTests.cs, SkillPathAuthorityTests.cs, CliReviewGapTests.cs.

**Interfaces**
- Add internal FileEntityTarget(string EntityKind, string Name, string BodyPath, string MetaPath, string VersionsDirectory).
- Add internal FileEntityCurrentState(RawMemberSnapshot Body, RawMemberSnapshot Meta).
- Add TransformAsync to IFileEntityTransactionCoordinator and FileEntityTransactionCoordinator. ExecuteAsync stays compatible.
- Add internal FileEntityContentSource enum (Disk, BuiltIn, PromotedAgent) and RawFileEntityContent<TMeta>(string Body, TMeta? Metadata, FileEntityContentSource Source). Preserve the existing promoted-agent raw source when no disk body exists.
- Add internal static McpResponse WithPersistedIdentity(this McpResponse response, string persistedIdentity) to ResponseBuilder in McpResponse.cs, matching the existing fluent extension style.

~~~csharp
Task<FileEntityMutationResult> TransformAsync(
    FileEntityTarget target,
    Func<FileEntityCurrentState, CancellationToken, ValueTask<FileEntityMutation>> prepare,
    CancellationToken cancellationToken = default);
~~~

- [ ] **Step 1: Pin full-content and public JSON regressions.** Add the following public MCP regression to ReservedAppendIntegrityTests.

~~~csharp
[Theory]
[InlineData("skill", "\n\n")]
[InlineData("agent", "\n")]
public async Task ReservedAppendPreservesCompleteBody(string kind, string separator)
{
    using var scope = new TestHelpers.StoreScope();
    var tools = new ScriniaMcpTools();
    string address = $"/{kind}/long-body";
    await tools.MemoryRemember(address, [new string('x', 9000) + "TAIL"]);
    string path = Path.Combine(
        PathRouter.ToFileEntityDir(kind, scope.WorkspaceDir), "long-body.md");
    string before = File.ReadAllText(path);
    var result = ResponseParser.Parse(await tools.MemoryAppend(address, "APPENDED"));
    result.Status.Should().Be("success");
    File.ReadAllText(path).Should().Be(before + separator + "APPENDED");
    Directory.GetFiles(Path.Combine(Path.GetDirectoryName(path)!, "versions"), "*.md")
        .Select(File.ReadAllText).Should().Contain(before);
}
~~~

Do not test through rendered Recall.Content. Include disk skill, built-in skill → first override, missing skill failure, missing agent current create behavior, metadata extensions/curated fields, forward-version refusal, and exact archived prior body. Preserve SkillLoad_LegacyNmp2Entry_IsNotFound unchanged per the user's clarification.

For CLI JSON, add this test to CliReviewGapTests, which already owns RunJsonAsync and the nonparallel collection. Add raw-file existence assertions for reserved rows. Ordinary MixedCase remains the current outward identity, not /mixedcase.

~~~csharp
[Theory]
[InlineData("/findings/identity")]
[InlineData("/skill/identity")]
[InlineData("/agent/identity")]
[InlineData("MixedCase")]
public async Task StoreJsonReturnsCommittedIdentity(string address)
{
    using var scope = new TestHelpers.StoreScope();
    using var provider = EmbeddingsHost.OverrideEmbeddingProviderForTest(null);
    string input = Path.Combine(scope.TempDir, "input.txt");
    await File.WriteAllTextAsync(input, "body");
    var (exit, json) = await RunJsonAsync(() =>
        new ScriniaCommands().Store(address, input, scope.WorkspaceDir, json: true));
    exit.Should().Be(0);
    var output = JsonSerializer.Deserialize(json, CliJsonContext.Default.CliStoreOutput)!;
    output.Name.Should().Be(address);
    output.Message.Should().StartWith("status: success");
}
~~~

- [ ] **Step 2: Run the regression before fixing it, then implement the lock-held transform.**

~~~powershell
rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~ReservedAppendIntegrityTests|FullyQualifiedName~StoreJsonReturnsCommittedIdentity"
~~~

TransformAsync validates target paths, enters workspace admission, enters the entity lock, recovers, captures complete RawMemberSnapshots, invokes prepare, validates that the returned mutation has the exact same target/version directory, then reuses existing archive/publish/verify/outcome behavior. ExecuteAsync delegates to the same private lock-held publication body. Do not expose user callbacks publicly or reacquire through ExecuteAsync while holding its lock.

~~~csharp
// The transform builds bytes from full content; it does not call SkillCreate.
string separator = target.EntityKind == "skill" ? "\n\n" : "\n";
string updated = raw.Body + separator + suffix;
byte[] newBody = Encoding.UTF8.GetBytes(updated);
return new FileEntityMutation(
    target.EntityKind, target.Name, target.BodyPath, target.MetaPath,
    target.VersionsDirectory, newBody, newMeta,
    deleteBody: false, deleteMeta: false);
~~~

The snippet belongs inside the prepare delegate. raw is constructed from captured bytes, embedded built-in skill, or the existing promoted-agent source; newMeta uses existing skill/agent metadata derivation and source-generated serialization, preserving unknown/curated fields. Preserve the two existing namespace-specific separators. Full read paths share raw loading and apply response truncation only when constructing the client envelope.

- [ ] **Step 3: Centralize successful identity projection without changing status.**

~~~csharp
internal static McpResponse WithPersistedIdentity(
    this McpResponse response, string persistedIdentity)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(persistedIdentity);
    return response with { Path = persistedIdentity, PersistedPath = persistedIdentity };
}
~~~

McpResponse is an existing sealed record. Ordinary writes pass their existing qualifiedName; reserved writes pass their already-resolved /skill/name or /agent/name. Preserve warnings and recovery metadata from FileEntityMutationResult. Never coerce a warning to success.

- [ ] **Step 4: Prove serial concurrent append and compatibility, then commit.** Coordinate two public appends against the same skill and agent using a gate inside transform preparation; assert both suffixes and original tail survive in either valid serial order, and archives contain full predecessors. Ensure the built-in scaffold occurs once.

~~~powershell
rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~ReservedAppendIntegrityTests|FullyQualifiedName~CliReviewGapTests|FullyQualifiedName~AgentFileEntityTests|FullyQualifiedName~SkillPathAuthorityTests|FullyQualifiedName~FileEntityTransactionTests"
~~~

Commit: fix: preserve complete reserved content and write identities.

### Task 6: Preserve exports and report actual bundle results

**Files**
- Create: src/Scrinia.Core/Bundles/BundleExportPublisher.cs.
- Modify: src/Scrinia.Core/Bundles/BundleFormatService.cs, src/Scrinia.Mcp/MemoryTools.Bundling.cs.
- Modify: src/Scrinia/Commands/BundleCommands.cs and ScriniaCommands.Memory.cs only where response projection requires it.
- Test: tests/Scrinia.Tests/BundleExportDisciplineTests.cs, BundleExitCodeTests.cs, BundleRoundTripTotalityTests.cs.

**Interfaces**
- New internal BundleImportSummary(BundleRestoreResult Restore, IReadOnlyList<string> TopicNames).
- New internal Task<BundleImportSummary> ImportTopicsWithResultAsync(ZipArchive zip, IMemoryStore store, string[]? filterTopics, bool overwrite, CancellationToken ct = default).
- Internal test overload appends BundleReadLimits limits before CancellationToken ct.
- Existing public tuple helpers project the same richer result; no signature changes.
- BundleExportPublisher.Publish(string preparedPath, string destinationPath) is internal static void. Both paths are caller-owned, same-directory staged output and final destination respectively; this helper never owns an arbitrary destination before replacement.

- [ ] **Step 1: Add destination-preservation and file-only result tests.** This existing fixture exercises a failure before replacement:

~~~csharp
[Fact]
public void ExportFailurePreservesExistingDestination()
{
    using var scope = new TestHelpers.StoreScope();
    BundleExportFixture.SeedValidTopic(TestHelpers.Store, "api", "note", "content");
    string target = Path.Combine(scope.WorkspaceDir, "backup.scrinia-bundle");
    byte[] previous = "existing backup"u8.ToArray();
    File.WriteAllBytes(target, previous);
    B0FaultSeam.FailPersistentlyAt(B0FaultSeam.FaultPhase.BeforeMove, target);
    try
    {
        Assert.Throws<DurableWriteException>(() =>
            BundleFormatService.ExportTopicsToZip(target, TestHelpers.Store, ["api"]));
    }
    finally { B0FaultSeam.ClearFaults(); }
    Assert.Equal(previous, File.ReadAllBytes(target));
}
~~~

Add an empty-topic MCP export with an existing .scrinia/exports/backup.scrinia-bundle and assert exact bytes survive tools.Export(["missing"], "backup"). Add this post-move failure case:

~~~csharp
[Fact]
public void ExportDirectorySyncFailureRestoresPriorBackup()
{
    using var scope = new TestHelpers.StoreScope();
    BundleExportFixture.SeedValidTopic(TestHelpers.Store, "api", "note", "content");
    string destination = Path.Combine(scope.WorkspaceDir, "backup.scrinia-bundle");
    byte[] previous = "existing backup"u8.ToArray();
    File.WriteAllBytes(destination, previous);
    bool moved = false;
    bool fired = false;
    DurableFile.FailureInjector = (phase, path) =>
    {
        if (phase == DurableWritePhase.BeforeMove && path == destination)
            moved = true;
        if (moved && !fired && phase == DurableWritePhase.BeforeDirSync &&
            path == Path.GetDirectoryName(destination))
        {
            fired = true;
            return new IOException("one-shot export directory-sync failure");
        }
        return null;
    };
    try
    {
        Assert.Throws<DurableWriteException>(() =>
            BundleFormatService.ExportTopicsToZip(destination, TestHelpers.Store, ["api"]));
    }
    finally { DurableFile.FailureInjector = null; }
    fired.Should().BeTrue();
    File.ReadAllBytes(destination).Should().Equal(previous);
}
~~~

Add file-only import through CLI JSON with an empty topic array and one new skill; assert success and FileEntityCount=1 in the internal summary. Repeat overwrite=false collision and all-skipped cases; keep existing warning/exit conventions. Add overwrite=true with absent incoming meta and prove old metadata is removed by Task 4's owned transaction.

- [ ] **Step 2: Implement single-owner export publication.** Build ZIP into an owned same-directory temporary file, close it, validate the successful result, then publish. Remove both destination-deleting catch/empty paths in BundleFormatService and MemoryTools.Bundling.

~~~csharp
string stagedPath = Path.Combine(
    Path.GetDirectoryName(destinationPath)!,
    "." + Path.GetFileName(destinationPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
// Only stagedPath and an explicitly created prior-backup path are attempt-owned.
~~~

When a destination already exists, preserve a same-directory owned prior backup before replacing it; stream copies rather than loading an unbounded export into memory. Use existing flush/atomic-write/directory-sync discipline. Record the prepared output hash. If publication throws after replacement, compensate only when the current destination still matches this attempt's output. Restore the old file (or remove this attempt's output if no prior file existed), verify, and synchronize. If compensation cannot be proven, retain the prior backup and identify its path in the existing failure diagnostic; do not erase recovery evidence. Successful publication removes only owned temporary/prior files. A cleanup error after proven publication does not pretend the export was rolled back.

Map publication/compensation failures to existing ErrorCodes.DurableWriteFailed. No general export recovery framework or new public error code is needed. Preserve successful bundle transport bytes and existing output-containment rules.

- [ ] **Step 3: Carry actual results through MCP/CLI.**

~~~csharp
BundleRestoreResult restored = await store.RestoreBundleAsync(plan, ct);
var summary = new BundleImportSummary(restored, selectedTopicNames);
bool changed = summary.Restore.EntryCount > 0 || summary.Restore.FileEntityCount > 0;
// Use changed for success/no-change projection, not TopicNames.Count alone.
~~~

selectedTopicNames comes from the validated selection; the restore result is authoritative for counts. Validate all declared file entities even when topic selection omits them. Keep the existing rule that file entities are selected only when the complete archive topic set is selected.

- [ ] **Step 4: Run bundle surface tests and commit.** The post-move failure test must use the same durable publication seam after refactoring; do not move the failure hook earlier and accidentally stop testing compensation.

~~~powershell
rtk dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~BundleExportDisciplineTests|FullyQualifiedName~BundleExitCodeTests|FullyQualifiedName~BundleRoundTripTotalityTests|FullyQualifiedName~BundleOutputContainmentTests|FullyQualifiedName~BundleAtomicRestoreTests"
~~~

Commit: fix: preserve bundle exports and report committed entity counts.

### Task 7: Integrate all workstreams and document the corrected guarantees

**Files**
- Modify living references: docs/architecture/core.md, docs/architecture/embeddings.md, docs/cli-reference.md, docs/security.md, docs/troubleshooting.md.
- Modify AGENTS.md only for current corrected skill lookup and recovery/limits guidance; preserve unrelated contributor instructions.
- Tests are those in this plan and both subplans; use existing benchmark configuration unchanged.

**Interfaces**
- Consumes all preceding task contracts and both completed subplans. Produces a verified integrated execution tree and a concise verification report alongside this plan; no new product interface.

- [ ] **Step 1: Check coverage against the spec and the explicit skill-lookup correction.** Every finding must have a failing-before/passing-after public regression. New infrastructure tests may start with new APIs; they do not substitute for a reproduced original bug. Confirm all persistent entry families use admission, all serialized DTOs use source generation, and every contributor sees the same eligible search snapshot.

- [ ] **Step 2: Update current documentation with actual behavior and exact limits.** Document legacy bundle refusal, stopping old writers during upgrade, recovery diagnostics/evidence paths, durable commit versus cleanup, default overwrite pair semantics, file-only results, safe export failure handling, and search/vector guarantees. Explain that direct edits to evidence are not an automatic repair procedure. Add actionable backup/recovery guidance using only commands that actually exist. Do not invent an unsupported recovery CLI.

- [ ] **Step 3: Run the integrated gate once, broadening only for failures or new changes.**

~~~powershell
rtk dotnet build Scrinia.sln
rtk dotnet test Scrinia.sln
rtk dotnet publish src/Scrinia/Scrinia.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:PublishTrimmed=true -o artifacts/review-remediation-publish
rtk git diff --check
~~~

Treat restore/network availability failures separately from code failures. Do not suppress analyzer or trimming warnings to make the gate pass. Run published scri help, then store/append/read and bundle export/import in a disposable workspace with an isolated SCRINIA_HOME; verify ordinary and reserved JSON writes and recovery DTO serialization on the trimmed binary. Reuse the vector subplan's completed before/after benchmark evidence instead of rerunning unchanged benchmarks; that subplan covers single-memory writes and the existing multi-memory lane. Keep MonitoringInProcessConfig.cs.

- [ ] **Step 4: Review and commit owned documentation/integration corrections.** Inspect staged diffs against the captured baseline to ensure no unrelated user work is included. If subagent-driven execution was chosen, follow its fresh task reviews and whole-branch review. If native was chosen, use one fresh whole-branch reviewer after verification. Fix confirmed findings and rerun only affected checks plus any required integrated gate.

Commit: docs: document persistence and retrieval remediation guarantees.

- [ ] **Step 5: Deliver evidence.** Report remediation commits, execution worktree path, exact build/test/trim results, performance comparison and costs, residual limitations, and the preserved original dirty files. No merge, package publication, or original-checkout reset is implied.

## Plan self-review record

- Spec sections 1–5 map to Tasks 1–6; section 6 maps to the search subplan; section 7 maps to the vector subplan; integration and living docs map to Task 7.
- All ten findings have explicit owners. The five Review Focus cases have named test owners.
- Internal interfaces are explicit; existing public signatures stay compatible except the approved additive default search overload.
- Skill fallback follows the user's subsequent correction. The August removal regression stays in force.
- The cleanup matrix distinguishes failure before decision, uncertain decision, and proven commit; acknowledged imports cannot roll back because journal deletion failed.
- Plans are proposed for user review. No product implementation has begun.
