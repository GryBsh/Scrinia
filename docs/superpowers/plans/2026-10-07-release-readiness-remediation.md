# Release Readiness Remediation Implementation Plan

> Historical plan, preserved during repository cleanup on 2026-12-02. The original
> instructions, status statements and unchecked tasks below record the plan at its
> stated date; they are not a current work queue, completion evidence, or authorization
> to execute it. Consult the current release assessment and later implementation history
> before reusing any proposed step.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Resolve the October 7 findings against the complete current candidate and produce truthful release evidence for Scrinia 0.6.0.

**Architecture:** Four linked plans preserve the candidate, repair persistence contracts, implement immutable embeddings delivery, and connect verified artifacts to release gates. Tracking transactions and plugin installation remain separate, small internal components. Existing public store and local stdio contracts remain intact.

**Tech Stack:** .NET 10, C#, xUnit, source-generated System.Text.Json, PowerShell 7, Bash, GitHub Actions, NuGet.

**Spec:** [Approved design](../specs/2026-10-07-release-readiness-remediation-design.md), committed as `a3dbc5fe`; user approved the written specification on 2026-10-07. Its historical awaiting-review wording predates that approval.

## Global Constraints

- Target: **Scrinia 0.6.0**, stable candidate, all active release units.
- Current checkout and all active dirty/untracked product inputs belong to the candidate. Preserve the user's changes and `.scrinia` data.
- The public `IMemoryStore` boundary remains unchanged. Both server surfaces use local stdio. No retired HTTP/web/merge functionality returns.
- Tracking journal: version **1**; exactly `config.json`, `.gitignore`, `.gitattributes`, `merge.config`; **16 MiB** per member state, **128 MiB** total decoded state, **192 MiB** serialized journal, **64 UTF-8 bytes** per operation ID.
- NMP: mandatory nonnegative decimal length, exact eight-hex CRC32, `BR+B64`, optional positive `C` no greater than **100,000**; decoded limit remains **64 MiB**. Valid empty content remains valid.
- Embeddings manifest: version **1**, **64 KiB**, **32** file records, **512 MiB** per file, **1 GiB** total; fixed plugin `scri-plugin-embeddings`; exact host version and current RID.
- Supported RIDs: `win-x64`, `linux-x64`, `osx-arm64`; payload lists in the approved spec are exact. Windows/Linux Vulkan source remains **0.25.0**, including provenance verification of the separate CPU dependency.
- New JSON DTOs use source-generated contexts. No general transaction framework, plugin marketplace or runtime Git invocation.
- Release archives contain `plugins/scri-plugin-embeddings/0.6.0/<rid>/`; NuGet contains the managed `scrinia` tool with sole command `scri`.
- Bundle installation is explicit setup only; source files remain unchanged; successful installation survives later configuration/model failures.
- All publication depends on all required validation lanes. Publish the same verified bytes without rebuilding. Public publishing remains a separately authorized action.
- Required missing native evidence is UNKNOWN. READY requires all applicable required gates; optional real GPU inference and opt-in benchmarks are not silently substituted for mandatory process/payload tests.

## Review Focus

1. Post-rename directory-sync failures must never turn a committed tracking change into rollback or erase uncertain evidence — Tasks 5, 11.
2. A cold process and a cache-hit read must both refuse unresolved tracking evidence; lock ordering must not deadlock — Task 6.
3. Malformed zero-length/CRC headers and mixed newline chunk boundaries must fail or decode consistently across full read, append and import — Tasks 7–8.
4. Concurrent installers, source replacement, existing mutable state and environment overrides must preserve data and report the actual completed stage — Tasks 10–12.
5. A clean native runner, a changed artifact after validation and a partial external publication must not be mistaken for a validated release — Tasks 2, 14–16.

---

## Plan set and dependency order

Read this coordinator and the approved spec before an individual plan. Task numbers are global.

| Plan | Tasks | Deliverable | Depends on |
| --- | --- | --- | --- |
| [A — Candidate and build](2026-10-07-release-readiness-a-foundation.md) | 1–3 | Preserved inputs, restored membership, portable test harness and warning policy | Written plan approval |
| [B — Recovery and encoding](2026-10-07-release-readiness-b-persistence.md) | 4–8 | Tracking decision/recovery/admission and strict linear NMP parsing | A |
| [C — Embeddings delivery](2026-10-07-release-readiness-c-delivery.md) | 9–12 | Shared payload policy, publishers and bounded setup installation | A; Task 12 also requires Task 6 |
| [D — Release integration](2026-10-07-release-readiness-d-integration.md) | 13–16 | Living docs, native validation, gated publication workflow, clean-candidate reassessment | B and C |

Execute sequentially by default. If the user chooses subagent-driven execution, fresh implementer/reviewer contexts follow these task boundaries; this table does not authorize simultaneous writers. Shared files (`DurableFile.cs`, `CliJsonContext.cs`, `ScriniaCommands.Setup.cs`, workflow files) have only one owner at a time.

## Execution preflight and evidence

- [ ] Confirm the user has reviewed this plan and selected an execution method. Apply that skill and `superpowers:using-git-worktrees` at execution time. Reuse an appropriate attached checkout when available; any isolated checkout must include the captured active dirty inputs, not only HEAD.
- [ ] Read repository instructions and `C:/Users/nickd/.codex/RTK.md`. Shell examples below use `rtk`; inside a checked-in script, its subprocesses need not be wrapped a second time. PowerShell command strings must not interpolate an outer shell's `$` expressions accidentally.
- [ ] Record `rtk git rev-parse HEAD`, `rtk git status --porcelain=v1 -uall`, and baseline file hashes before mutations. Historical assessment logs under `docs/reviews/release-readiness/2026-10-07/` are append-only evidence, not scratch outputs.
- [ ] Use a fresh `artifacts/release-remediation/<run-id>/` for outputs and `docs/reviews/release-readiness/<run-id>/` for logs. A run ID is UTC timestamp plus short SHA; do not reuse the original October 7 directories.
- [ ] Before each source commit, run `rtk proxy dotnet build Scrinia.sln -c Release` and `rtk proxy dotnet test Scrinia.sln -c Release --no-build`. A failed baseline prevents a green intermediate commit: keep Tasks 1–3 changes pending until these gates pass, then make the foundation commit with exact changed paths. Do not commit unrelated user files or memory outputs. Subsequent tasks commit only after their targeted checks and these contributor gates pass.
- [ ] Retain red/green results for behavioral changes. Reversible documentation/analyzer edits use existing checks, without tests that merely duplicate their implementation.
- [ ] Use .NET engineering/code-review guidance and invoke the repository UX polish skill when the implementation reaches user-visible setup/recovery copy. Documentation changes receive the required documentation review. Reviews must check the approved contract, not expand it.

Plans remain local planning artifacts. Do not commit these implementation plans as product changes. Commit source, tests and maintained release requirements selectively during execution. No product edit, quarantine, workflow dispatch or publication has been performed by preparing this plan.

## File ownership map

| Responsibility | Primary files |
| --- | --- |
| Preservation | Ignored archive and evidence scripts in Task 1; exact retired paths listed there |
| Portable harness/analyzers | Test collections, plugin CLI fixture, global-tool lifecycle fixture, `Directory.Build.props`, named warning sites |
| Tracking state format | New `src/Scrinia.Core/Migration/TrackingRecoveryJournal.cs`, existing configuration JSON context and durable-format registry |
| Tracking transaction | New `TrackingTransaction.cs`; `LegacyMigrationState.cs` delegates orchestration |
| Admission | `WorkspaceAdmission.cs`, `WorkspaceConfig.cs`, `FileMemoryStore.cs`, exception translation |
| NMP grammar/scanning | New `Encoding/Nmp2Header.cs`, `Encoding/Nmp2BodyScanner.cs`; existing strategy, chunk encoder and append/import callers |
| Runtime payload contract | New `release/embeddings-payloads.json`, build-time shared staging tool; both publisher scripts |
| Installer | New CLI `Commands/EmbeddingsBundleManifest.cs`, `EmbeddingsBundleInstaller.cs`; source-gen context, setup integration |
| Release validation/publication | `scripts/release/` tooling, reusable validation workflow, CI/checks/release orchestration |
| Living guidance and status | README, AGENTS, NMP_SPEC, current docs, Unreleased notes, root release map/report |

## Requirement-to-task coverage

| ID | Implementing tasks | Final evidence |
| --- | --- | --- |
| RR-BLD-01 | 1–3, 16 | Forced clean Release build |
| RR-BLD-02 | 3, 16 | Zero-warning nonincremental log |
| RR-TST-01 | 1–8, 10–12, 14, 16 | Default suite and per-project TRX |
| RR-TST-02 | 2, 14 | Environment collection and native fixture results |
| RR-CI-01 | 13–14 | Existing tracked workflow targets |
| RR-CI-02 | 14, 16 | Successful runs identified by final SHA |
| RR-CI-03 | 1, 13 | Exact embedded/disk/doc skill sets |
| RR-CI-04 | 13, 16 | Configured XML-doc build, accurately named |
| RR-PKG-01 | 9, 14–16 | Evaluated version, tool metadata and artifact identity |
| RR-PKG-02 | 1, 9, 14 | Fresh package content tests |
| RR-PKG-03 | 14, 16 | Hashed fresh nupkg |
| RR-PKG-04 | 9, 14 | Windows native provenance and load checks |
| RR-PKG-05 | 9–12, 14, 16 | Native Linux archive/install evidence |
| RR-PKG-06 | 9–12, 14, 16 | Native macOS archive/install evidence |
| RR-PKG-07 | 2, 14 | Isolated lifecycle, both host handshakes, immutability |
| RR-PKG-08 | 9–12, 14 | Extracted Windows archives and setup |
| RR-DOC-01 | 12–14 | Executed installation instructions |
| RR-DOC-02 | 5–6, 13 | Decision-specific recovery guidance |
| RR-REC-01 | 4–6 | Fault/restart/admission matrix |
| RR-REC-02 | 6, 16 | Bundle/file-entity regression suite |
| RR-COMP-01 | 7–8 | Strict parser and caller matrix |
| RR-API-01 | 6, 8, 13–14 | Unchanged store surface, both stdio modes |
| RR-REL-01 | 9, 14–16 | Clean SHA/0.6.0 identity and eligibility status |
| RR-REL-02 | 9–14 | One nested layout across artifacts and docs |
| RR-ADV-01 | 16 | Final dependency advisory scan and triage |
| RR-ADV-02 | 13–15 | Corrected drift and publication dependency graph |
| RR-ADV-03 | 8 | Exact section slices and bounded scanner work |

## Plan self-review record

The plan splits the approved scope without changing release identity or user choices. Every mapped requirement has implementation and evidence owners. The five review-focus classes have explicit regression steps. New interfaces are declared in their producing task and consumed by name; executable snippets illustrate critical paths without introducing a second public API. Task 16 reports unavailable native/publication evidence rather than manufacturing success. Implementation remains pending plan review and execution-method selection.
