# Release Candidate and Build Foundation Implementation Plan

> Historical plan, preserved during repository cleanup on 2026-12-02. The original
> instructions, status statements and unchecked tasks below record the plan at its
> stated date; they are not a current work queue, completion evidence, or authorization
> to execute it. Consult the current release assessment and later implementation history
> before reusing any proposed step.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Preserve all candidate inputs, remove verified retired files from active roots, and make Release tests portable and warning-clean.

**Architecture:** Preserve before changing membership. Use existing test isolation and analyzer mechanisms; fix process artifact selection instead of assuming a developer's Debug outputs.

**Tech Stack:** .NET 10, PowerShell, xUnit, MSBuild analyzers.

**Spec:** [Approved design §§2, 5, 9](../specs/2026-10-07-release-readiness-remediation-design.md); [coordinator and all global constraints](2026-10-07-release-readiness-remediation.md).

## Global Constraints

- Target **0.6.0**, current checkout and all release units; preserve dirty CLI/help/CRLF changes, active untracked `CliHelpTextTests.cs`, and `.scrinia` content.
- Never use blanket compiler/resource exclusions to hide retired files.
- Suppress only test/benchmark CA1707 and justified xUnit1030/xUnit1031 by narrow scope; other warnings are fixed or locally justified by verified framework ownership.
- Native RIDs are `win-x64`, `linux-x64`, `osx-arm64`. No test may depend on stale Debug binaries.
- Baseline evidence is retained. A source commit must satisfy the coordinator's contributor build/test gates.

## Review Focus

1. Retired trees contain ignored files or cloud reparse entries — Task 1 inventory must preserve them without following external links.
2. A file changes while being archived — Task 1 must refuse source removal.
3. Environment-changing tests run in competing xUnit collections — Task 2 assigns one nonparallel collection per assembly and retains the process lock.
4. Clean Release Linux/macOS has no Debug/win-x64 assembly or `.exe` shim — Task 2 uses build-produced paths and platform names.
5. Framework-owned disposable fixtures already clean up asynchronously — Task 3 must not double-dispose them to silence CA1001.

---

## File map

Task 1 owns only preservation outputs and the exact retired paths. Task 2 owns `tests/Scrinia.Plugin.Embeddings.Tests/{EmbeddingsPluginCliTests,EmbeddingsPluginInitTests,EmbeddingsPluginReindexTests,ModelDownloadIntegrityTests}.cs`, that project's `.csproj`, a new `ProcessEnvironmentCollection.cs` in that project, and `tests/Scrinia.Tests/{GlobalToolInstallTests,ModelRelocationTests,PluginDiscoveryDiagnosticTests}.cs` plus environment-mutating test attributes discovered in Step 2. Task 3 owns analyzer configuration and the exact warning sites below. Existing project files have no nested AGENTS instructions discovered during planning.

### Task 1: Preserve the assessed candidate and quarantine retired inputs

**Files:** Create ignored `archive/release-remediation-<run-id>/restore-manifest.json` and an evidence-only `preserve-retired.ps1`; preserve and remove only the paths in this list:

```text
src/Scrinia.Core/Merge
src/Scrinia.Merge
src/Scrinia.Server
tests/Scrinia.Merge.Tests
tests/Scrinia.Tests/MergeConfigRoundTripTests.cs
tests/Scrinia.Tests/MetaMergeSymmetricParityTests.cs
tests/Scrinia.Tests/ReconcileConflictCopyTests.cs
tests/Scrinia.Tests/ReconcileDurableFormatTests.cs
tests/Scrinia.Tests/ReconcileMetaProvenanceTests.cs
tests/Scrinia.Tests/ReconcileScanTests.cs
src/Scrinia.Mcp/skills/merge-safety.md
```

**Interfaces:** Consumes the original `candidate-files.csv`, `candidate.patch`, retirement commits `a8554d09`/`ec743cc3`, and current Git inventory. Produces restoration records `{originalRelativePath, archiveRelativePath, kind, length, sha256, linkTarget, attributes}` and an active-candidate inventory. No product API change.

- [ ] Capture a fresh complete inventory including ignored descendants of these exact roots. Compare retirement provenance against the cited commits. Save current tracked binary diff with `rtk git diff --binary --output=<evidence-path>` and untracked active files separately. Check every resolved source/destination, each real link target, and cloud-backed reparse behavior. Preserve empty directories and link identity in the manifest.
- [ ] Use an evidence-only PowerShell script with this containment primitive; reject archive collisions before copying. Resolve every parent component and inspect real link targets before traversal; a reparse flag alone is neither rejection nor permission to recurse.

```powershell
function Assert-Contained([string]$Root, [string]$Candidate) {
    $basePath = [IO.Path]::GetFullPath($Root).TrimEnd('\','/')
    $fullPath = [IO.Path]::GetFullPath($Candidate)
    if (-not $fullPath.StartsWith($basePath + [IO.Path]::DirectorySeparatorChar,
            [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path is outside the permitted root: $fullPath"
    }
    return $fullPath
}
function Assert-SameFile([string]$Source, [string]$Copy) {
    if ((Get-Item -LiteralPath $Source).Length -ne (Get-Item -LiteralPath $Copy).Length -or
        (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash -cne
        (Get-FileHash -LiteralPath $Copy -Algorithm SHA256).Hash) {
        throw "Preservation verification failed: $Source"
    }
}
```

- [ ] Copy to a new archive destination with native `Copy-Item -LiteralPath`, preserving all enumerated descendants. Verify the entire copied inventory and write the restoration manifest. Re-enumerate/hash the source immediately before removing it with native `Remove-Item -LiteralPath`. On mismatch, stop that item and retain both copies. Do not remove unknown new children. Verify no live process writes these retired roots during the operation.
- [ ] Exercise the helper on temporary in-workspace fixtures: nested ignored file, empty directory, collision destination, changed source after copy, and a link pointing outside the allowed root. Expect preservation for the first two and refusal/no removal for the latter three. Retain the recorded assertions; do not add a permanent product test suite for this one-time operation.
- [ ] Run `rtk proxy dotnet build Scrinia.sln -c Release --no-incremental -v minimal`. Expected: retired namespace errors gone; remaining actual diagnostics captured for Tasks 2–3. Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter "FullyQualifiedName~PackagingAndDocsMergeRetirementTests|FullyQualifiedName~CliHelpTextTests|FullyQualifiedName~Nmp2ChunkedEncoderTests"`. Expected: retirement and preserved user behavior pass, or a concrete current failure to repair within its owner task.
- [ ] Compare active input hashes to the captured list: only positively retired inputs disappear. Do not commit ignored preservation output. Keep active user changes available in the implementation checkout. Defer the foundation commit until Task 3's full green gate; most quarantined paths are already untracked and require no Git removal.

### Task 2: Serialize environment mutations and resolve native test artifacts

**Files:** Modify the Task 2 file map above; `tests/Scrinia.Tests/Shared/NoBaseStartupTests.cs`; retain `tests/Scrinia.TestDoubles/ProcessEnvironmentLock.cs`. Locate the existing `GlobalWorkspaceConfigCollection` definition in `tests/Scrinia.Tests/ConsolidateReembedTests.cs` rather than introducing a second definition.

**Interfaces:** Existing `ProcessEnvironmentLock.Acquire()` and `EnvironmentVariableScope(string,string?)` remain. Produce plugin-assembly metadata key `EmbeddingsCliPath`, populated by an MSBuild project target. Per-assembly collection name is `ProcessEnvironment` in plugin tests and existing `GlobalWorkspaceConfigCollection.Name` in core/CLI tests; xUnit collections cannot serialize across assemblies, so retain the cross-process guard.

- [ ] First run the current `EmbeddingsPluginCliTests` from Release with its referenced Debug artifact unavailable in an isolated checkout. Run the current global-tool lifecycle on a native Unix lane when available. Record failures caused by the hard-coded path/name, not a fabricated unit failure.
- [ ] Find every mutation using `rtk proxy rg -n 'SCRINIA_HOME|EnvironmentVariableScope|SetEnvironmentVariable' tests -g '*.cs'`. Assign each home-mutating class to its assembly's single nonparallel collection; move plugin model-download tests out of their private collection. Retain inner parallel cold-start requests and `ProcessEnvironmentLock` around environment mutation/restore.

```csharp
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection
{
    public const string Name = "ProcessEnvironment";
}
// Apply [Collection(ProcessEnvironmentCollection.Name)] to each plugin test class
// that sets SCRINIA_HOME, including ModelDownloadIntegrityTests.
```

- [ ] Add a build-only `ProjectReference` from plugin tests to `Scrinia.Plugin.Embeddings.Cli.csproj` with `ReferenceOutputAssembly="false"`. Add a target before `GenerateAssemblyInfo` that invokes `GetTargetPath` on that project using the current `Configuration` and effective RID, then emits `AssemblyMetadata("EmbeddingsCliPath", <absolute TargetPath>)`. Use MSBuild `MSBuild` task `TargetOutputs`, not recursive `bin` search or a fallback to Debug. Assert exactly one existing path at fixture startup.

```csharp
string cliAssembly = typeof(EmbeddingsPluginCliTests).Assembly
    .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>()
    .Single(a => a.Key == "EmbeddingsCliPath").Value
    ?? throw new InvalidOperationException("The build did not supply EmbeddingsCliPath.");
string toolFileName = OperatingSystem.IsWindows() ? "scri.exe" : "scri";
// GlobalToolInstallTests: use toolFileName in initial install, update cycle,
// executable discovery and uninstall assertions (all four current .exe searches).
```

- [ ] Preserve every lifecycle assertion and both host handshakes. Add a fixture assertion that the resolved plugin path contains the current build configuration from `AssemblyConfigurationAttribute`, exists, and is not selected by another configuration's stale output. Use `ProcessStartInfo.ArgumentList`; explicitly redirect stdin for stdio protocols and bound exit waits. Exercise paths containing spaces and non-ASCII names by making the isolated fixture root `scrinia lifecycle ü <guid>`.
- [ ] Run `rtk proxy dotnet test tests/Scrinia.Plugin.Embeddings.Tests/Scrinia.Plugin.Embeddings.Tests.csproj -c Release --filter "FullyQualifiedName~EmbeddingsPluginCliTests|FullyQualifiedName~ModelDownloadIntegrityTests|FullyQualifiedName~EmbeddingsPluginInitTests|FullyQualifiedName~EmbeddingsPluginReindexTests"` and `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter "FullyQualifiedName~GlobalToolInstallTests|FullyQualifiedName~ModelRelocationTests|FullyQualifiedName~NoBaseStartupTests"`. Expected: genuine startup/lifecycle passes; optional model/network skips are recorded by name. Required native startup is not skippable.
- [ ] Defer commit until Task 3's full green gate, then include these exact fixture/project changes in the foundation commit.

### Task 3: Establish the narrow warning policy and repair actionable warnings

**Files:** Modify `Directory.Build.props`; `benchmarks/Scrinia.Retrieval.Benchmarks/Core/AgenticScriniaRetriever.cs`; `tests/Scrinia.Benchmarks/{HintReadPathBenchmarks,LoadIndexBenchmarks,VectorWriteBenchmarks,WritePathBenchmarks}.cs`; `tests/Scrinia.Retrieval.Benchmarks.Tests/{AgenticIngestPromptsTests,AgenticScriniaRetrieverTests,AnswererDateFormatTests,LlmAgentHarnessTests,LoCoMoLoaderTests,LongMemEvalLoaderTests,MemBenchLoaderTests,OpenAiCompatibleBenchLlmClientTests,ScriniaRetrieverTests,SentenceMaxSimRerankerTests}.cs`. Additional newly exposed warning sites must be named in the execution record before editing, with the same rule policy.

**Interfaces:** No public API change. Consumes current analyzer output; produces zero-warning Release compilation without broadening product suppressions.

- [ ] Capture fresh full nonincremental build diagnostics after Task 1; do not treat the original 288 warnings as complete because compilation stopped early. Group unique diagnostics by code/file/line.
- [ ] Add the narrow MSBuild group below, preserving existing suppressions and existing product warnings-as-errors. Do not suppress entire analyzer categories or all warnings in tests.

```xml
<PropertyGroup Condition="$(MSBuildProjectName.EndsWith('.Tests')) OR $(MSBuildProjectName.EndsWith('.Benchmarks'))">
  <!-- Underscore test names and deliberate synchronous test assertions are intentional. -->
  <NoWarn>$(NoWarn);CA1707;xUnit1030;xUnit1031</NoWarn>
</PropertyGroup>
```

- [ ] Repair CA1050 with the existing test namespace; CA2016 by naming and passing each handler's cancellation token into `ReadAsStringAsync(ct)`; CA1866 with `StartsWith(char)`; CA1859 with concrete private types where assignments prove them. Hoist repeated immutable CA1861 arrays to clearly named `private static readonly` fields only when callees do not mutate them.

```csharp
// Preserve cancellation in fake HTTP handlers as well as production code.
string body = await request.Content!.ReadAsStringAsync(cancellationToken);
// Use character overloads for single-character checks.
bool reserved = name.StartsWith('/') || name.StartsWith('@');
```

- [ ] For each CA1001 site, inspect its actual cleanup method. Keep xUnit `IAsyncLifetime.DisposeAsync` and BenchmarkDotNet `[GlobalCleanup]` ownership; apply a class-local `SuppressMessage` with the precise cleanup method named when the analyzer cannot infer the framework contract. If a field actually leaks, dispose it in that existing cleanup path. Fix CA1816 with `GC.SuppressFinalize(this)` only in a real IDisposable implementation that owns the lifecycle. Do not add duplicate disposal interfaces to benchmark fixtures.
- [ ] Run the affected retrieval test project and then `rtk proxy dotnet build Scrinia.sln -c Release --no-incremental -v minimal` followed by `rtk proxy dotnet test Scrinia.sln -c Release --no-build`. Expected: zero errors/warnings and passing default suite. Record counts and explained optional skips; any newly exposed baseline failure is assigned to its actual owner and repaired before committing.
- [ ] Stage the explicit reviewed foundation paths with `rtk git add -- <paths>` (use the execution record's real list, never `git add .`) and commit `fix: restore release candidate build and portable test harness`. Include only active user edits intentionally reconciled with these deliverables; preserve unrelated work unstaged. Record the resulting hash and a new candidate inventory for later plans.
