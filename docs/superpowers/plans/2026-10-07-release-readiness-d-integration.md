# Release Validation and Integration Implementation Plan

> Historical plan, preserved during repository cleanup on 2026-12-02. The original
> instructions, status statements and unchecked tasks below record the plan at its
> stated date; they are not a current work queue, completion evidence, or authorization
> to execute it. Consult the current release assessment and later implementation history
> before reusing any proposed step.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make documentation, validation and publication agree on one clean 0.6.0 candidate, then reassess every release requirement with fresh evidence.

**Architecture:** A read-only validation workflow builds all native/archive/package artifacts and emits an aggregate identity manifest. Separate approved publication downloads those same artifacts, stages a draft, publishes NuGet and finally exposes the GitHub release, with durable progress and idempotent verification. Existing assessment history is preserved.

**Tech Stack:** .NET 10 build tooling, GitHub Actions, PowerShell/Bash, xUnit, NuGet, GitHub CLI.

**Spec:** [Approved design §§7–11](../specs/2026-10-07-release-readiness-remediation-design.md); [coordinator](2026-10-07-release-readiness-remediation.md). Requires A, B and C.

## Global Constraints

- Stable **0.6.0**, tag **v0.6.0**, final exact SHA; no rebuilding in publication.
- All three required native RIDs must pass: **win-x64**, **linux-x64**, **osx-arm64**. Record resolved OS/architecture and SDK, not just runner labels.
- Validation has no publication secret or release write permission. CI artifact storage is permitted.
- Public publication and any needed remote push/dispatch follow available user authorization; no branch-protection changes are included.
- One immutable managed NuGet tool and six archives (plain/embeddings for three RIDs). Both host stdio surfaces and the installed plugin process are validated.
- Historical dated changelog/spec/evidence entries remain unchanged. Add release notes to Unreleased.
- Missing required evidence means UNKNOWN/UNVERIFIED; confirmed failure means NOT READY. Optional model inference and long-running benchmarks are identified separately.

## Review Focus

1. Equal skill counts conceal different names or obsolete embedded resources — Task 13 compares exact sets.
2. Documentation implies network-free setup/serve or deletion of uncertain recovery evidence — Task 13 uses actual new behavior.
3. Clean native test/install paths differ from developer paths, modes or dependencies — Task 14 validates extracted artifacts on matching machines.
4. A successful validation run belongs to another SHA or its artifact bytes change — Tasks 14–15 reject identity mismatch.
5. NuGet succeeds but GitHub publication fails — Task 15 records identity and retries only remaining verified operations; Task 16 never claims public eligibility from metadata absence.

---

## File map

Task 13 owns living Markdown and `scripts/release/Check-ReleaseContracts.ps1` plus `.github/workflows/checks.yml`. Task 14 owns `scripts/release/Validate-Release.ps1`, build-tool `ReleaseArtifactManifest.cs`, `ReleaseLifecycle.cs`, `NativePayloadProbe.cs`, and `.github/workflows/release-validation.yml`/`ci.yml`. Task 15 owns `scripts/release/Publish-ValidatedRelease.ps1`, `.github/workflows/release.yml`, and publication progress tests. Task 16 owns evidence and current root release map/report; it does not edit implementation to conceal failing gates.

### Task 13: Align maintained documentation and enforce exact contracts

**Files:** Modify `README.md`, `AGENTS.md`, `NMP_SPEC.md`, `CHANGELOG.md`, `docs/{installation,plugin-authoring,getting-started,cli-reference,troubleshooting,security}.md`, `docs/architecture/{overview,cli,core,embeddings}.md`, `src/Scrinia/package-readme.md`; `.github/workflows/checks.yml`; create `scripts/release/Check-ReleaseContracts.ps1`; extend existing resource/package retirement tests only where behavior now needs an exact-set assertion.

**Interfaces:** `Check-ReleaseContracts.ps1 -Root <repo> -Configuration Release` exits nonzero on exact skill-set mismatch, version drift or workflow target drift. It consumes the built MCP assembly's resource list in addition to disk/docs and evaluated MSBuild version. It does not claim comprehensive public API documentation coverage.

- [ ] Run existing `checks.yml` commands and collect actual coverage limitations. Replace count-only skill checks with exact seven-name comparisons: `auditor`, `chaos-engineer`, `debugger`, `evolutionary`, `onboarder`, `qa`, `self-reflector`. Compare disk filenames, embedded resource suffixes and the named README/getting-started table sections. Do not parse all unrelated tables. Exercise the checker against temp copies with one same-count substitution and one extra embedded resource; expect nonzero.

```powershell
$expectedNames = @('auditor','chaos-engineer','debugger','evolutionary','onboarder','qa','self-reflector') | Sort-Object
function Assert-ExactNames([string[]]$Actual, [string]$Source) {
    $sorted = @($Actual | Sort-Object)
    if ($sorted.Count -ne $expectedNames.Count -or
        @(Compare-Object $expectedNames $sorted -CaseSensitive).Count -ne 0) {
        throw "Built-in skill names differ in $Source"
    }
}
```

- [ ] Evaluate `Version` from MSBuild; reject project `<Version>` overrides and production-source literals that reintroduce release identity outside the canonical props. Check CLI and both MCP ServerInfo versions against evaluated metadata. Existing historical docs/test vectors are not production version sources. Replace obsolete CI targets with current solution/default suite. Rename `xml-doc-coverage` to `xml-doc-build` unless documentation emission and a real coverage policy are actually configured; retain and run the specified `-warnaserror:CS1591` command and state its scope accurately.
- [ ] Edit living installation text to the actual two supported commands and required immutable hierarchy; remove standalone plugin `dotnet tool install` claims. New copy should include:

```text
Extract the embeddings archive for your operating system, then run ./scri setup
(scri.exe setup on Windows). Setup copies the verified plugin into
SCRINIA_HOME/plugins/scri-plugin-embeddings/0.6.0/<rid>/.

If scri is installed through NuGet, run:
scri setup --embeddings-source <extracted-release-directory>

The extracted files remain unchanged. A checksum detects changed bundle contents;
it does not establish who published them. macOS uses the CPU/Metal backend.
```

- [ ] Document installed-but-configuration-failed and model-failed retry behavior, selected-provider conflicts, no implicit serve bundle install, separate legacy migration, and model download locations. Correct README list default using actual `scri list --help`; workspace MCP count is eleven with shared surface identified separately. Replace nonexistent CLI `scri recall` with `scri show`. State first-run Model2Vec/GGUF network use and optional remote providers without claiming all inference/setup is offline.
- [ ] Add decision-specific recovery guidance: stop older writers; preserve/backup the entire workspace and journal; prepared recovery only accepts proven states; committed cleanup failure is success with retained evidence; ambiguous legacy complete/unreadable evidence requires investigation and is never fixed by blindly deleting the journal. No dedicated recovery CLI is invented. Update AGENTS' old parked recovery finding and now-enforced skill/version/XML checks. Document strict NMP metadata and preserved CRLF/empty compatibility in NMP_SPEC and Unreleased notes.
- [ ] Run exact contract checker, configured XML-doc build, package/retirement/help tests. Apply documentation and repository UX polish reviews to changed living copy. Compare hashes of all preexisting historical dated spec/changelog content (excluding added Unreleased text) to the captured baseline. Contributor gates, then commit `docs: align release installation and recovery contracts`.

### Task 14: Validate one exact candidate and retain its artifacts

**Files:** Create `.github/workflows/release-validation.yml`, `scripts/release/Validate-Release.ps1`, build-tool `ReleaseArtifactManifest.cs`, `ReleaseLifecycle.cs`, `NativePayloadProbe.cs`, `tests/Scrinia.Tests/ReleaseArtifactIdentityTests.cs`; modify `.github/workflows/ci.yml`, `checks.yml`, build-tool Program and test project references as needed.

**Interfaces:** `Validate-Release.ps1 -Revision <40-char-sha> -Rid <rid> -Output <new-dir>` checks the checkout SHA and clean status before outputs, invokes existing publishers, archives/extracts, and invokes build-tool validation. Build-tool commands `verify-artifacts --manifest <path> --root <dir> --sha <sha> --version <version>`, `lifecycle --package <candidate.nupkg> --baseline-package <local-test-baseline.nupkg> --bundle-root <extracted-root> --output <evidence-dir>`, and `native-probe --payload <installed-rid-directory> --rid <rid>` exit nonzero on any failed required stage. Manifest DTOs use the build tool's new `ReleaseToolsJsonContext`.

```csharp
internal sealed record ReleaseArtifact(string Name, long Length, string Sha256, string Kind, string? Rid);
internal sealed record ReleaseArtifactManifest(int Version, string Commit, string PackageVersion,
    string RunId, string SdkVersion, ReleaseArtifact[] Artifacts);
// Manifest version 1. Kind = nuget | plain-archive | embeddings-archive.
// Exactly one NuGet record and exactly two archives per supported RID.
```

- [ ] Add identity tests with tiny real files and a manifest: wrong SHA/version, modified byte, extra/missing archive, duplicate name/RID, unsafe artifact path and mismatched count must fail. Use fixed 40-character test SHAs; compare hashes from streamed file reads. Add a fixture proving changed bytes of identical length are rejected.

```csharp
Assert.NotEqual(
    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("before"u8)),
    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("after!"u8)));
// Feed these equal-length contents through the real verify-artifacts command;
// its first run passes and its post-replacement run must exit nonzero.
```

- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter FullyQualifiedName~ReleaseArtifactIdentityTests`; initial red: no verified artifact manifest protocol. Implement hash/size/identity validation, exact expected set and safe paths. Record per-job SDK/OS/architecture in job evidence; aggregate manifest includes primary SDK and references the complete per-lane logs.
- [ ] Build reusable workflow entry points below. For manual validation accept exact SHA input; for CI pass the resolved event SHA. Checkout that revision in every job and record `git rev-parse HEAD`. Pin checkout/SDK/action versions according to existing repository policy; record actual SDK output and fail an SDK mismatch between lanes rather than silently calling previews equivalent. Use an available .NET 10 SDK consistently; do not invent a version that has not been verified installed/available.

```yaml
on:
  workflow_call:
    inputs:
      revision:
        required: true
        type: string
  workflow_dispatch:
    inputs:
      revision:
        required: true
        type: string
permissions:
  contents: read
```

- [ ] Add build/check job with forced nonincremental Release build, default suite, exact contract checks, XML-doc command and package tests. Native matrix jobs depend on it, use `windows-latest`/win-x64, `ubuntu-latest`/linux-x64 and a verified ARM64 macOS runner/osx-arm64. Assert `RuntimeInformation.ProcessArchitecture` before native execution; cross-publish alone is not evidence. `fail-fast: false` collects all failures. CI calls this workflow; there is no retired Merge test lane or separate unguarded package-push job.
- [ ] Publish plain and embeddings trees using existing scripts. Archive the root manifest and full nested subtree; use native zip/tar preserving executable modes. Extract into a fresh directory and compare exact members/hashes. Separate the executable from native allowlist comparison on macOS. Invoke the installed plugin's actual stdio initialize/initialized handshake with model acquisition faked or absent; ensure protocol stdout is clean and process exit is bounded. Native probe loads approved libraries by absolute path with `NativeLibrary.Load`, checks missing dependencies and frees handles; install documented OS loader dependencies on runners where required. A missing Vulkan loader or wrong-architecture native is a failed required payload test, not a skipped GPU test. Real GPU inference remains separately optional.
- [ ] Implement full isolated package lifecycle using a local feed and a unique tool-path, home, workspace and shared base. Pack a test-only lower prerelease fixture `0.6.0-validation-baseline.1` into a separate feed area, install it, then update to the exact candidate `0.6.0` nupkg produced by this run. Verify both `scri serve` and `scri shared serve` initialize/initialized handshakes, version, store/show/forget and package-tree immutability before/after. Run candidate setup with `--embeddings-source` and extracted-host sibling setup in separate homes; fake model HTTP responses in harness with verified fixture bytes, and retain one actual documented setup smoke when network is available. Uninstall and assert shim removal. Never publish or aggregate the fixture package as a release artifact.
- [ ] Capture each external process exit/stdout/stderr and timed-stage outcome; failed cleanup must not mask the original failed stage. Preserve isolated-home state on failure for diagnosis. Mutable files must remain below the isolated home/workspace, never the package/extracted source. Do not weaken existing lifecycle tests to mere help output.
- [ ] Aggregate only after all native and package jobs succeed. Upload the one nupkg, six archives, evidence and manifest as CI artifacts with the exact run ID/SHA. Aggregate verifies hashes again. No secrets are inherited into validation; no release-upload write permissions exist. Run locally supported lanes and the existing/default tests; remote native lanes require available authorization/runners and remain unverified until run. Contributor gates, then commit `ci: validate exact release artifacts across native platforms`.

### Task 15: Gate publication and make partial progress reviewable

**Files:** Replace `.github/workflows/release.yml`; create `scripts/release/Publish-ValidatedRelease.ps1`, `tests/Scrinia.Tests/ReleasePublicationTests.cs`; add build-tool progress validation command and `ReleaseToolsJsonContext` DTO registrations.

**Interfaces:** `Publish-ValidatedRelease.ps1 -ValidationRunId <id> -Revision <sha> -Version <version> -ArtifactRoot <dir> -ProgressPath <path> -ValidateOnly` performs read-only eligibility/identity checks; omitting `-ValidateOnly` is only used in separately approved publication. Secrets arrive through environment, never manifest/progress/logs. Progress JSON v1 fields: commit, version, validationRunId, manifestSha256, draftReleaseId, assetsVerified, nugetVerified, releasePublished; every completed external action is confirmed against service state and exact artifact digest before advancing. Test transport runs an isolated fake `gh`/`dotnet` executable via a supplied test-only process runner, not the user's credentials.

- [ ] Add transport-level tests that simulate: failed native validation run, wrong run SHA, wrong tag target, changed local hash, missing eligibility, draft upload failure, NuGet success then GitHub publish failure, retry after each partial outcome, existing identical artifact and existing different artifact. Assert no external write occurs before every identity check passes; an already published different artifact is a conflict, never skip-duplicate success.
- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter FullyQualifiedName~ReleasePublicationTests`; initial red: existing release-published trigger/build/push path lacks these gates.
- [ ] Replace release-published trigger with explicit manual gated orchestration. Download artifacts of the selected successful validation run; query that run's repository/workflow/conclusion/head SHA, validate manifest and local hashes, and require tag v0.6.0 to resolve to the same SHA. Confirm package destination ownership and secret availability through the release environment; public NuGet metadata absence is not permission. The workflow gets contents-write and NuGet secret only in its final approved publish job. Validation does not inherit secrets. Do not configure branch protection or an environment's reviewers automatically.
- [ ] Implement the external action order and persist progress after every confirmed step using atomic local replacement; upload progress with an `if: always()` evidence step. Store the manifest digest/run/SHA in draft release metadata so a new runner can recover identity even if its local progress write was interrupted. Reconcile remote outcomes on retry before sending a write.

```text
verify selected successful run + SHA + version + tag + all artifact digests
-> create/reuse matching draft release
-> upload missing exact assets; verify downloaded remote asset digests
-> push exact local nupkg; confirm remote package identity/content
-> publish matching draft GitHub release
-> persist and retain final progress
```

- [ ] Remove `--skip-duplicate`, `--clobber` and all pack/publish compilation steps from publication. If NuGet modifies package signing/envelope bytes, verify immutable package entry contents and metadata against the intended package with explicit normalization of service-added signature entries; never treat HTTP 409 alone as identity proof. Store both original uploaded package digest and verified remote package digest/content manifest. If the service cannot provide enough proof, stop with an explicit conflict/unknown status rather than pushing/relabeling another artifact.
- [ ] Test secrets are redacted and never written into progress. Test fake NuGet success/GitHub failure resumes at the remaining GitHub step after identity checks, without a second rebuild/push. Test mismatch on retry refuses all writes. Run validation-only mode against local/fake artifacts and workflow graph checks; actual publishing is outside this implementation task. Contributor gates, then commit `ci: publish only validated release bytes with resumable progress`.

### Task 16: Verify the clean final candidate and refresh readiness

**Files:** Preserve historical baseline report under a new dated evidence directory; update root `RELEASE-REQUIREMENTS.md`, `RELEASE-READINESS.md`; create final evidence manifest/logs under fresh ignored review/artifact roots. No production code change belongs here unless a failed gate is explicitly routed back to its owning task and reverified.

**Interfaces:** Consumes final committed product SHA, all active-input reconciliation records, validated artifact manifest and native run IDs. Produces all 27 requirement statuses with command/log/hash/SHA evidence and an honest READY/NOT READY/UNVERIFIED verdict. Root report is an assessment, not publication authorization.

- [ ] Run whole-branch review appropriate to the chosen execution method, including .NET correctness and user-facing copy. Resolve material findings in their owner tasks. Compare public store contract and retired-surface checks; inspect tracking lock order, source-gen registrations and post-commit catch paths. Do not count review completion as test evidence.
- [ ] Reconcile every initially dirty/untracked active product file against the final candidate: included unchanged, deliberately amended with diff, or preserved separately with reason. Stage/commit only intended candidate files; preserve unrelated `.scrinia`, task reports and archive data. Capture final source SHA. Create a clean verification checkout through supported worktree tooling, or reuse a suitable clean attached worktree at that exact SHA, and verify no omitted untracked runtime input is required.
- [ ] Run the following with fresh output directories, recording exit code, full logs, SDK/OS, elapsed time and per-project results. No stale `--no-build` result is accepted before a successful build of that exact candidate/configuration.

```text
rtk proxy dotnet build Scrinia.sln -c Release --no-incremental -v minimal
rtk proxy dotnet test Scrinia.sln -c Release --no-restore --logger trx --results-directory artifacts/release-final/test-results
rtk proxy dotnet build Scrinia.sln -c Release -warnaserror:CS1591
rtk proxy pwsh -NoProfile -File scripts/release/Check-ReleaseContracts.ps1 -Root . -Configuration Release
rtk proxy dotnet pack src/Scrinia/Scrinia.csproj -c Release --no-restore -o artifacts/release-final/feed
rtk proxy dotnet list Scrinia.sln package --vulnerable --include-transitive --format json --no-restore
```

- [ ] Run Task 14 Windows validation locally and obtain matching native Linux/macOS runs using authorized remote execution. Use `Validate-Release.ps1` against the exact SHA and each native RID. Preserve generated artifact identities. If no runner/authorization is available, finish all available local work and explicitly mark the remaining requirements UNKNOWN; request only the specific missing remote action if needed, not renewed approval of completed implementation.
- [ ] Triage every reported dependency advisory against the final graph and document disposition. A clean NuGet scan does not certify native dependencies. Record optional real GPU/long-benchmark checks as not run unless selected; they cannot hide failed required native-load/handshake checks. Re-run only affected gates after any repair, then repeat the full final candidate gate if its source SHA changed.
- [ ] Preserve the original failure report verbatim before refreshing the current report. Update all 27 map IDs using the coordinator coverage table. Include six Windows/Linux natives, version/RID setup flow, recovery compatibility, publication eligibility and the exact final clean SHA. Link each status to retained evidence; do not turn absent remote runs, unknown ownership, or a failed cleanup into PASS. Record zero-warning build and explained skipped tests precisely.
- [ ] Commit the maintained requirements map and report only after contributor gates remain green: `docs: record final 0.6.0 release readiness evidence`. The report-only commit changes checkout identity: validate that resulting SHA before claiming it is a release candidate, or retain the prior explicitly named source SHA as the release target. If validation targets the report commit, regenerate artifacts/manifest at that SHA once; do not chase self-referential report hashes. Public release remains a separate final action with exact validated bytes available for review.

## Completion record

The executor reports changes, fresh tests, final candidate SHA, evidence locations and any remaining UNKNOWN requirements. A positive release verdict requires all required evidence, including native lanes and eligibility as defined by the map. A technically fixed checkout with unavailable native evidence is described as implemented but unverified, not release-ready.
