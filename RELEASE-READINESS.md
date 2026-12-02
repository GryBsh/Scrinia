# UNVERIFIED for release — architecture candidate has partial platform evidence

Refreshed **2026-12-02** for stable Scrinia **0.6.0**, all release units, at committed
product candidate **830818ce866b98aeaffcea18c3a4234b937b6d1e**. The exact candidate passed
the full Release suite and native Windows validation. **Linux, macOS, a hosted release
aggregate, and current publication setup remain unverified for this candidate.** This is
a documentation refresh from retained execution evidence, not a new release-validation run.
Requirements and verification recipes remain in [RELEASE-REQUIREMENTS.md](RELEASE-REQUIREMENTS.md).

Local `main` was fast-forwarded from `eb8f04408bef4be6bfe2f641c2043d429ec14907` to this
candidate on December 2. The integration record reports no push or publication. Local
`main` is ahead of the cached `origin/main`; no remote refresh was performed for this
documentation task. The later cleanup commits are not additional release validation.

The architecture candidate changes embedding configuration, legacy persona handling,
persistence naming and recovery, workspace runtime ownership, and deterministic retry
timing. The earlier November 29 assessment of `f2c7d89b` is retained below as history;
its platform results, package hashes and hosted aggregate do **not** validate `830818ce`.

## Evidence for the committed candidate

The retained completion report and exact-revision receipts establish the following on
Windows with .NET SDK **10.0.203**:

| Check | Recorded result at `830818ce` |
| --- | --- |
| `dotnet build Scrinia.sln -c Release` | PASS; zero warnings and errors. The command did not request `--no-incremental`. |
| `dotnet test Scrinia.sln -c Release --no-build` | PASS; **6,292 passed, zero failed, 58 skipped**, in 1,214.86 seconds. |
| Release contracts | PASS; exact seven built-in skills, canonical 0.6.0 version, CLI/MCP metadata, and current workflow targets. |
| `dotnet build Scrinia.sln -c Release -warnaserror:CS1591` | PASS; zero warnings and errors. XML emission and comprehensive public API documentation coverage remain unconfigured. |
| OpenCode frozen dependency install, typecheck, and plugin tests | PASS; **18 tests passed**, zero failed. |
| `Validate-Release.ps1 -Rid win-x64` | PASS; **12 top-level stages plus 32 lifecycle stages**, all exit zero. Includes package creation, trimmed ReadyToRun publishes, archives, extracted bundles, setup, native payload checks, and local stdio lifecycle. |

The full-suite totals comprise Core tests **5,585 passed / 58 skipped**, embeddings
**76 / 0**, retrieval harness **274 / 0**, LongMemEval V2 worker **76 / 0**, and agent
benchmark harness **281 / 0**. These are default automated tests; no live benchmark,
model inference, retrieval-quality, or performance result is claimed.

The Windows lane retained these exact bytes. They are local artifacts, not a complete
three-platform release aggregate:

| Artifact | Bytes | SHA-256 |
| --- | --- | --- |
| `scrinia.0.6.0.nupkg` | 3,976,769 | `564d7fad0746978a95cca627a16cf87ded4998f3af246815144469b12a106836` |
| `scrinia-0.6.0-win-x64-plain.zip` | 21,947,159 | `af7d6b280e0501cde85e0a5801b8682aee068a6204856135c00caa7a438369e8` |
| `scrinia-0.6.0-win-x64-embeddings.zip` | 64,018,385 | `a4cf62d3cc9708d23a8f946e0006dfd0cc32fcc4fd18a4575f1e0c21922ea463` |

## Local integration and working-tree limits

The December 2 fast-forward preserved 190 unrelated modified files and 37 untracked
files byte-for-byte. Five overlapping test files carried only line-ending changes;
their CRLF convention was reapplied to the incoming content. The merged working
checkout then passed a Release solution build with zero warnings/errors, **86 affected
tests**, and release contracts. The full suite and Windows release lane were not rerun
in that dirty checkout. In particular, the preserved benchmark development was compiled,
but the clean candidate's 6,292 passes do not validate those uncommitted changes.

Subsequent cleanup and focused benchmark-development checks have their own evidence and
do not extend the release claim here. Benchmark work remains paused. No live model or
benchmark run, Linux/macOS lane, publication, or remote configuration change was performed
as part of this refresh.

## Requirement results for `830818ce`

| Requirement IDs | Classification | Status | Evidence and remaining scope |
| --- | --- | --- | --- |
| RR-BLD-01 | Required | PASS | Exact candidate and post-merge Release builds passed. |
| RR-BLD-02 | Required | UNKNOWN | Recorded builds emitted zero warnings/errors, but the existing forced/nonincremental criterion is not established by their command receipts. |
| RR-TST-01, RR-TST-02 | Required | PASS | Exact-candidate full suite, including 76 embeddings tests; retained isolation contract. These results exclude later working changes. |
| RR-CI-01, RR-CI-03, RR-CI-04 | Required | PASS | Current workflow-target/skill/version contracts and exact XML diagnostic build passed locally. |
| RR-CI-02 | Required | UNKNOWN | Clean-candidate local checks passed; no exact-candidate hosted aggregate or Linux/macOS lane is retained. |
| RR-PKG-01 through RR-PKG-04, RR-PKG-07, RR-PKG-08 | Required | PASS | Exact version/package contracts and complete Windows package, archive and lifecycle lane. Platform coverage is limited to Windows. |
| RR-PKG-05, RR-PKG-06 | Required | UNKNOWN | Linux and macOS were not run for this candidate. Earlier candidate results cannot substitute. |
| RR-DOC-01, RR-DOC-02 | Required | PASS | Windows setup execution and retained scoped architecture/recovery reviews, including documentation corrections. |
| RR-REC-01, RR-REC-02 | Required | PASS | Reviewed architecture/recovery corrections and exact-candidate regression suite; internal deferred limitation is described below. |
| RR-COMP-01 | Required | PASS | Encoding sources unchanged from the previously reviewed candidate; current full suite passed. |
| RR-API-01 | Required | PASS | Reviewed local workspace/shared stdio registrations and current contract/lifecycle checks. |
| RR-REL-01 | Candidate publication gate | UNKNOWN | Stable 0.6.0 remains selected; new exact-source aggregate and current environment, credentials, ownership, destination and tag checks are outstanding. |
| RR-REL-02 | Resolved contract | PASS | Windows lane proves explicit bundled-plugin installation into the established version/RID hierarchy; other native lanes remain separate gates. |
| RR-ADV-01 | Advisory | UNKNOWN | Latest retained NuGet advisory scan is November 29 at the earlier candidate; no current scan was run. |
| RR-ADV-02 | Advisory | PASS | Scoped architecture and documentation review findings were corrected and independently reviewed; no broader fresh polish review is claimed. |
| RR-ADV-03 | Advisory | PASS | Encoding sources unchanged from the retained bounded-complexity review; no performance execution claimed. |

No gate was waived. The retained evidence contains no unresolved required failure for
this candidate; the missing required evidence keeps the verdict **UNVERIFIED**.

## Review history and evidence locators

The architecture work received whole-branch review followed by targeted corrections and
independent scoped reviews. At `53f3d255`, the full suite recorded 6,288 passes, two failures
and 58 skips. The failures were obsolete persona-migration and recovery-precedence test
expectations. The reviewed test-only correction in `830818ce` preceded the successful
full rerun above; the failed run is preserved rather than relabeled as passing.

A pre-existing internal committed-decision replay limitation remains a nonblocking
follow-up: an ambiguous commit callback can return a new evidence reference absent from
the durable journal. The path retains the previous validated reference and protected
journal. No normally wired mixed-participant factory or public aggregate writer exposes
that path. This is distinct from the corrected ambiguous rollback-evidence behavior.

Execution records remain in local external evidence bundles, not in the distributed
repository. The following logical locators identify the inspected records without
embedding machine-specific paths:

| Evidence bundle | Inspected records |
| --- | --- |
| `scrinia-architecture-simplification-20261201` | `completion-report.md`; `final-checks-830818ce/` logs, seven outcome JSON files and revision marker; `native-win-x64-830818ce/lane-artifacts.json`, 12 stage outcomes and lifecycle completion; `preserved-review/` correction and closure reviews. |
| `scrinia-architecture-local-merge-20261202` | `merge-summary.md`, `merge-result.json`, and `post-merge-{build,tests,contracts}` logs and zero-exit receipts. |

The inspected completion report has SHA-256
`4cd07de80907384097f8304a2d08a636903ad1dde8100b2f6f427fc3be433068`;
the merge summary has SHA-256
`99bf5aa2bde841cdbf873c1a61f32f85e9e762bf55d182e1dd8fc43f606e80c6`.
Retain these bundles with any release handoff. Missing receipts require revalidation,
not an assumption that a similarly named run succeeded.

## Next release assessment

For the finalized release source, establish the forced warning-clean build criterion,
run the maintained Linux and macOS lanes using the same candidate package bytes, and
obtain the exact-source hosted aggregate. Recheck NuGet advisories, publication settings,
ownership, destination/tag state and artifact availability before any authorized release.
The November 29 environment/secret/variable observations below are dated history, not a
current external-state check. No new tag, push or publication is authorized by this report.

## Historical assessment — November 29, 2026

The following assessment is preserved for candidate `f2c7d89b` only. Its present-tense
statements describe November 29, including remote `main`, artifact availability and
publication setup. Its earlier publication recipe does not apply to `830818ce`.

**Historical verdict: UNVERIFIED for publication — technical release gates passed.**

Assessed **2026-11-29** for stable Scrinia **0.6.0**, all release units, at committed candidate **f2c7d89bf10243eb8fd0df487defb7f9f536a0b9**, matching local and remote `main`. **No known code, test, or packaging blocker remains. Publication setup is still incomplete.** This assessment neither authorizes nor executes a release.

The candidate includes the watcher fix and nine regression cases committed on November 25. That seven-file change is the only committed delta from the previously reviewed October 27 candidate. Production sources, release workflows, and packaging inputs have no uncommitted changes. Unrelated dirty tests/benchmark development, memories, and reports are excluded; release the validated artifacts rather than rebuilding from this working tree. Benchmark work remains paused. Nothing was tagged, published, deployed, or committed during this assessment.

### November 29 execution and artifact evidence

- [Checks workflow](https://github.com/GryBsh/Scrinia/actions/runs/45639966573): completed successfully for the exact candidate.
- [Exact release validation](https://github.com/GryBsh/Scrinia/actions/runs/45639966839): completed successfully for the exact candidate, including Windows x64, Linux x64, macOS ARM64, and aggregate verification.
- Both runs completed on November 25; their status, source identity, and artifact availability were rechecked on November 29.
- Downloaded build evidence confirms a fresh nonincremental Release build with **zero warnings and errors**, SDK **10.0.203**, and **6,038 tests passed, zero failed, 22 skipped** across five TRX files. The embeddings suite passed **74/74**, including all nine watcher regressions.
- Exact skill/version contracts, workspace/shared/plugin protocol checks, native lifecycle/recovery/loader checks, and XML diagnostic build passed. XML emission/API coverage is not configured; that job does not establish comprehensive XML documentation coverage.
- Refreshed November 29 NuGet advisory scan: **19 projects, no reported vulnerable packages**, including transitive dependencies. An isolated metadata export of the exact candidate was restored because local assets referenced an old checkout location. This covers that Windows dependency graph and NuGet advisories, not every platform-specific graph, native binaries, or unknown vulnerabilities.

Managed package SHA-256: `e9533b7212f54968ec0e17b71a8e832ca28749969fc1f71b20053df9b9964341`.

The aggregate artifact is `validated-release-45639966839-f2c7d89bf10243eb8fd0df487defb7f9f536a0b9`, Actions artifact ID **15037291387**, with archive digest `sha256:13c31b809f43b71f44f2a9a2c2316de3a68583a4d7f08a95900a84ebffbf1d09`. It is available and expires **2027-02-23T14:58:47Z**. Publication must consume these validated bytes. This assessment downloaded the small build evidence, not the full aggregate; the hosted aggregate verified all seven shipping artifacts, and publication preflight must verify downloaded bytes again.

### November 29 publication setup

Live GitHub metadata still shows **zero environments, no repository secrets, and no repository variables**. The authenticated account has administrative access to this personally owned repository; these are observed empty listings, not assumed permission failures. The existing publication workflow requires:

1. Configure the **`release` GitHub environment** and its intended approval settings.
2. Add **`NUGET_API_KEY`** as a secret available to the publication job.
3. Set **`SCRINIA_NUGET_OWNER`** to the authorized NuGet owner and **`SCRINIA_NUGET_OWNERSHIP_CONFIRMED`** to `scrinia:<owner>`. Publishing authority must be established by that owner.

These are existing workflow requirements, not additional product changes. See `.github/workflows/release.yml` and `scripts/release/Publish-ValidatedRelease.ps1`. No secret values were requested or read.

When publication is explicitly authorized, create `v0.6.0` at the exact candidate and dispatch publication with revision `f2c7d89bf10243eb8fd0df487defb7f9f536a0b9`, validation run **45639966839**, and version **0.6.0**. The exact tag and read-only preflight are required before publication writes. The tag and GitHub release are currently absent, consistent with the instruction not to publish. They are planned release actions, not missing product tests.

The public NuGet `scrinia` index returned HTTP 404. That does not establish package ownership or publishing authority. No existing 0.6.0 public artifact collision was identified. Main is unprotected and the repository has no rulesets; this observation does not create an additional release gate.

Apple signing/notarization and a completed LongMemEval run are **not established release requirements**. Native macOS functional validation passed without an Apple Developer ID certificate; unsigned-archive Gatekeeper trust is outside that claim.

### November 29 requirement results

Authority and verification recipes remain in [RELEASE-REQUIREMENTS.md](RELEASE-REQUIREMENTS.md); its November 29 section supersedes historical candidate-specific statements.

| Requirement IDs | Classification | Status | Evidence and scope |
| --- | --- | --- | --- |
| RR-BLD-01, RR-BLD-02 | Required | PASS | Exact clean Release build, zero warnings/errors; retained build log |
| RR-TST-01, RR-TST-02 | Required | PASS | Full exact-candidate suite, watcher regressions, unchanged isolation contracts; retained TRX |
| RR-CI-01 through RR-CI-04 | Required | PASS | Both exact-SHA workflows, tracked targets, contracts, scoped XML diagnostic build |
| RR-PKG-01 through RR-PKG-08 | Required | PASS | Canonical version, managed package, all native lanes, exact artifact aggregation |
| RR-DOC-01, RR-DOC-02 | Required | PASS | Unchanged installation/recovery guidance and retained reviews; native setup execution |
| RR-REC-01, RR-REC-02, RR-COMP-01 | Required | PASS | Unchanged reviewed integrity/recovery implementation and exact-candidate regression suite |
| RR-API-01 | Required | PASS | Local workspace/shared stdio contracts, package scope, native operations |
| RR-REL-01 | Candidate publication gate | UNKNOWN | Source/version/artifacts fixed; environment, credentials, and ownership unresolved; tag/authorization remain future release actions |
| RR-REL-02 | Resolved contract | PASS | Explicit setup installs the bundled plugin into the verified version/RID hierarchy |
| RR-ADV-01 | Advisory | PASS | Fresh NuGet scan of 19 projects reports no vulnerable packages; platform/native limitations above |
| RR-ADV-02 | Advisory | PASS | Unchanged reviewed living guidance and retained review-remediation UX evidence; publication setup gap explicitly retained |
| RR-ADV-03 | Advisory | PASS | Encoder unchanged from retained bounded complexity review; no performance execution claimed |

No gate was waived. No required technical gate failed. The overall publication verdict remains **UNVERIFIED** until the unresolved publication gate is satisfied.

### November 29 review reuse, evidence, and next checks

Reused the completed October 27 code/design and repair reviews for unchanged inputs, plus the independent November 24 seven-file watcher review. No full code/design review was rerun solely for this status request. Previously inventoried policy, workflow, and documentation hashes still match; source delta and dirty-state exclusions were recorded. Fresh checks covered remote source identity, CI, artifact availability, publication configuration, and dependency advisories.

- [Source identity and fingerprints](artifacts/release-readiness-20261129/source-evidence.json)
- [Hosted CI, artifact, and test evidence](artifacts/release-readiness-20261129/ci-evidence-20261129.json)
- [Publication metadata](artifacts/release-readiness-20261129/publication-state.json)
- [Dependency advisory receipt](artifacts/release-readiness-20261129/dependency-advisory-evidence.json)
- [NuGet scan](artifacts/release-readiness-20261129/nuget-vulnerabilities-20261129.json)
- [Watcher review](artifacts/opencode-temp-watch-20261124/review.md)
- [Earlier remediation and review record](docs/superpowers/plans/2026-10-27-confirmed-review-remediation.md)

Pre-refresh documents are preserved under `artifacts/release-readiness-20261129/` with `.before-refresh` suffixes.

Next action: configure the existing publication environment, credential, and ownership settings. Recheck those settings, destination/tag state, and artifact availability immediately before authorized publication. If source or shipping inputs change, run new exact-SHA validation; otherwise reuse the validated bytes and run the publication workflow's preflight. Assessment documents remain uncommitted. Benchmark work remains paused.
