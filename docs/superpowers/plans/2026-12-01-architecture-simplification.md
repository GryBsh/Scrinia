# Architecture Simplification Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Implement the approved maintenance reduction in five independently testable stages while preserving durable data, public compatibility, and paused benchmark work.

**Architecture:** Keep the six shipping projects. Consolidate configuration, retire normal persona authoring with legacy compatibility, remove internal scaffolding, then move production lifetime ownership to explicit runtime instances. Evaluate HTTP retry replacement only after behavior and footprint evidence exists.

**Tech Stack:** .NET 10, C#, xUnit, existing Microsoft.Extensions host/DI packages, PowerShell release checks; BCL-only configuration reader and TimeProvider. Polly.Core is a later candidate, not an already selected dependency/version.

**Spec:** [Approved architecture simplification design](J:/SynologyDrive/Source/repos/workspace-scrinia/Scrinia/docs/superpowers/specs/2026-12-01-architecture-simplification-design.md).

## Global Constraints

- The existing 0.6.0 version remains unchanged.
- Preserve NMP/2 and active durable JSON schemas, identifiers, enum strings, filenames, checksums, limits, and recovery authorization.
- Preserve workspace admission and locking order, proven-commit handling, uncertain-outcome evidence, freshness checks, and rollback proof.
- Keep the ten workspace and ten shared MCP tool families and their names.
- Keep native ML dependencies optional. Do not add hosting or a DI container dependency to Core.
- Keep configuration reload watchers disabled in stdio hosts. Preserve secret transport and the workspace-only shared-enabled setting.
- Leave existing unrelated working-tree changes alone. Legacy static entry points needed by current consumers, including paused benchmark code, remain usable during runtime migration.
- Benchmark work remains paused. Publication is not authorized by this plan.
- Every shell command starts with `rtk`; use `rtk proxy` where no specialized wrapper is appropriate.

## Review Focus

1. An explicitly empty high-precedence credential must not fall through to a lower-precedence secret; configuration task tests pin this.
2. A legacy persona collision or blocked shared base must not cause deletion, partial links, or information disclosure; persona policy/access tasks pin this.
3. CLR renaming must not change old journal bytes or accepted enum strings; persistence compatibility tasks pin this.
4. An absent injected service, borrowed resource, or timed-out drain must not select/dispose another runtime's dependencies; runtime isolation/shutdown tasks pin this.
5. HTTP cancellation and Retry-After must survive clock/library changes without duplicate dispatch or response leaks; resilience tests pin this.

## Execution Order and Ownership

The work spans independent subsystems, so use separate plans rather than one oversized task list. Execute in the approved order. Do not run product-code stages in parallel against shared files.

| Order | Plan | Deliverable |
| --- | --- | --- |
| 1 | [Embedding configuration](J:/SynologyDrive/Source/repos/workspace-scrinia/Scrinia/docs/superpowers/plans/2026-12-01-embedding-configuration.md) | All supported settings reach one reader; CLI/plugin paths retain fallback and secret boundaries. |
| 2 | [Persona retirement](J:/SynologyDrive/Source/repos/workspace-scrinia/Scrinia/docs/superpowers/plans/2026-12-01-persona-retirement.md) | Normal persona authoring/prompting ends; legacy access, intentional deletion, bundles, and recovery remain. |
| 3 | [Persistence naming cleanup](J:/SynologyDrive/Source/repos/workspace-scrinia/Scrinia/docs/superpowers/plans/2026-12-01-persistence-naming-cleanup.md) | Dead facades disappear; live types and test seams have role names with unchanged formats. |
| 4 | [Workspace runtime ownership](J:/SynologyDrive/Source/repos/workspace-scrinia/Scrinia/docs/superpowers/plans/2026-12-01-workspace-runtime-ownership.md) | Production hosts own their services, work, and session state; compatibility APIs remain. |
| 5 | [Resilience simplification](J:/SynologyDrive/Source/repos/workspace-scrinia/Scrinia/docs/superpowers/plans/2026-12-01-resilience-simplification.md) | Deterministic timing and an evidence-based HTTP retry library decision. |

Preserve the user's previously selected execution style: a separate implementer and reviewer for each task, followed by whole-branch review. Each worker owns only the files listed by its task, knows that others may have unrelated work in the repository, and must not revert that work. The orchestrator reviews interface consistency across tasks.

## Preparation and Commit Discipline

- [ ] Read the approved spec and applicable subsystem plan before implementing. Verify HEAD contains the OpenCode fixes and approved documentation; do not restart the prior design discussion.
- [ ] Inspect checkout/worktree status. This planning session observed 195 modified tracked files, predominantly unrelated benchmark/test/memory changes, with shipping `src` clean. Reuse a suitable clean existing checkout if available; otherwise create an isolated worktree from the committed plan baseline using the app's worktree tool and the worktree skill. Do not stash, relocate, clean, or discard the user's dirty checkout.
- [ ] Record the execution base SHA and `git status --short`. In an isolated checkout, run the normal Debug build/default suite once to establish its own baseline; do not infer success from an earlier checkout's CI. Do not enable opt-in benchmarks or contact model endpoints.
- [ ] For each task, add the stated regression first where behavior is being fixed, observe the intended failure, implement the narrow change, and run the stated tests. Pure renames/deletions use existing compatibility tests plus focused invariants rather than meaningless implementation-mirroring tests.
- [ ] Before every commit, inspect its actual diff, run `rtk proxy git diff --check`, and stage only task-owned changes. Never use `git add .` or include unrelated earlier edits. An exact file list is still unsafe if that file contains unrelated pre-existing hunks; isolation or hunk staging is required.
- [ ] Obtain the task's independent review, resolve confirmed issues, and commit the coherent result. Update plan checkboxes with evidence; do not mark a task complete just because source was edited.

## Whole-Branch Verification and Handoff

- [ ] Confirm every subsystem acceptance condition in the approved spec has a test/evidence result. For conditional Polly adoption, record either adopted-with-evidence or retained-existing-engine-with-reason; an inconclusive experiment is not permission to ship both engines.
- [ ] Run a final whole-branch code/design review. Recheck configuration-to-provider integration, both persona surfaces, retained-journal recovery, resource ownership, and dependency graph. Fix confirmed findings and rerun affected checks.
- [ ] Run the maintained local candidate checks, using the actual candidate checkout and keeping their output distinct:

```powershell
rtk proxy dotnet build Scrinia.sln -c Release
rtk proxy dotnet test Scrinia.sln -c Release --no-build
rtk proxy pwsh -NoProfile -File scripts/release/Check-ReleaseContracts.ps1 -Root . -Configuration Release
rtk proxy dotnet build Scrinia.sln -c Release -warnaserror:CS1591
```

Expected: all commands exit 0, no failed tests, exact release contracts pass. The XML diagnostic command does not establish comprehensive XML-doc coverage. The default test suite excludes opt-in performance benchmarks; do not add `Category=LongRunningBenchmark`.

- [ ] If hook/scaffold behavior changed, run `rtk proxy bun run typecheck` and `rtk proxy bun test plugin.test.ts` from `tests/opencode-plugin`; install frozen dependencies only if missing, using its existing lockfile and script-disabled installation.
- [ ] Present the resulting local commits, remaining limitations, and exact candidate SHA. Native validation uses the maintained `release-validation.yml` workflow on `win-x64`, `linux-x64`, and `osx-arm64` when pushing/dispatching that candidate is authorized. Do not claim these platforms passed based only on local tests. No Apple signing certificate is newly required by this plan.
- [ ] Keep publication separate: do not create a release/tag, upload a package, or invoke `Publish-ValidatedRelease.ps1`. Do not resume benchmark processes. Remote push/validation is a concrete handoff after local implementation if not already authorized for this candidate.

## Plan Self-Review Record

Completed on 2026-12-01 by the orchestrator. Coverage maps to 15 tasks: configuration 1–2, persona retirement 1–4, persistence cleanup 1–3, runtime ownership 1–4, resilience 1–2. The five review-focus cases have explicit assertions in their owning tasks. Cross-plan reader signatures use full configuration keys; internal dependencies remain Core-to-host compatible; runtime initialization publishes one fixed services view; shutdown completion is distinct from a timeout result. Corrected a release check that could otherwise consume stale build output, included half-open tests explicitly, and moved retry-evaluation evidence to a tracked documentation directory. The plans contain interfaces/assertions rather than implementation bodies; five subsystem documents keep each stage independently executable.

Execution handoff waits for the user's review of this plan. Preserve the previously selected separate implementer/reviewer method; design approval is already recorded and is not being reopened.
