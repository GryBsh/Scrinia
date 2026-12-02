# Scrinia release requirements

Format version: **1**. Discovered **2026-10-07**. Mapping baseline: `6a8d4a78151dc8238ea18ef2bf3839b66c2fed9d` plus the inspected working tree. Current assessment: [RELEASE-READINESS.md](RELEASE-READINESS.md).

Mapping refreshed **2026-12-02** for the architecture product candidate
`830818ce866b98aeaffcea18c3a4234b937b6d1e`. This refresh preserves the existing gate IDs
and stable 0.6.0 decision. The discovery baseline above is historical; it is not the
candidate assessed in the paired report.

This map covers the public `scrinia` NuGet tool (`scri`), its local workspace/shared stdio MCP servers, and plain/embeddings release archives for `win-x64`, `linux-x64`, and `osx-arm64`. Core, MCP, plugin abstractions, and embeddings libraries are included as dependencies. No independent library-package release was found in the release workflow. Retired HTTP/web/merge components are outside the release units; their accidental inclusion remains relevant. Model files and workspace state are mutable runtime assets, not package contents.

The user explicitly selected **current checkout and all release units** on 2026-10-07. This authorizes assessment and local verification, not fixes, commits, publication, or lifecycle transitions. A readiness verdict does not authorize a release.

## December 2 refresh: architecture candidate and evidence boundaries

Local `main` was fast-forwarded to `830818ce` on December 2. The retained exact-candidate
evidence includes a clean committed-source Release build, 6,292 passing tests with
58 skips, release contracts, the XML diagnostic build, 18 OpenCode tests, and 44 native
Windows stages. Linux, macOS and a hosted release aggregate were not produced for this
candidate. The plain Release build receipt does not request `--no-incremental`, so it
does not establish the existing RR-BLD-02 forced-build criterion. No gate is waived.

The dirty merged working checkout separately passed a Release build, 86 focused tests
and release contracts. Those checks do not establish a full-suite or package result for
the pre-existing benchmark changes. The integration record reports no push or publication;
local `main` is ahead of the cached remote-tracking branch. Benchmark work remains paused.
Cleanup and focused verification of separate development changes do not extend this
release assessment automatically.

Use the paired report's dated results and evidence locators. The November 29 hosted
aggregate and platform passes belong to `f2c7d89b`; they are historical evidence only for
the new candidate. Publication configuration, destination/tag state and NuGet advisories
were not rechecked during this documentation refresh. The prior empty GitHub listings
must not be treated as current facts. The existing publication workflow requirements
remain applicable, and publication still needs separate authorization.

The architecture design and completion reviews add no release gate. They inform the
affected configuration, persona compatibility, runtime ownership and recovery checks.
The source comparison from `f2c7d89b` to `830818ce` includes changes to `checks.yml`,
`Check-ReleaseContracts.ps1`, living guidance and one embeddings configuration test file;
the release-validation/publication workflows, publishers, canonical props, encoding
sources and embeddings runner configuration are unchanged. Exact local contract checks
were repeated. Prior broad claims that every policy/document input was unchanged are
therefore limited to their dated assessments below.

## Historical refresh — November 29: watcher fix validated; publication setup pending

This section records November 29 observations for `f2c7d89b` only. Statements about
current `main`, hosted artifacts, external settings and next publication actions are
historical; the December 2 assessment above supersedes them for `830818ce`.

This section supersedes earlier candidate-specific status below. Stable 0.6.0 is assessed at
`f2c7d89bf10243eb8fd0df487defb7f9f536a0b9`, matching both local and remote `main`.
All release units remain in scope. The user-approved seven-file watcher fix is the only
committed delta from the October 27 candidate. Unrelated dirty test/benchmark development,
memories, and reports are excluded from the release candidate; benchmark work stays paused.

Checks `45639966573` and exact release validation `45639966839` passed on November 25 and
were rechecked on November 29. The clean candidate has 6,038 passing tests, zero failures,
22 skips, all three native lanes, and successful artifact aggregation. The artifact remains
available. Reuse those results only for the exact source and validated shipping bytes;
do not rebuild a release from the dirty working tree. No Apple signing certificate or
completed memory benchmark is an established release gate.

The release definitions and other previously inventoried policy/document sources are
unchanged. Current fingerprints, the seven-file delta, dirty-state exclusions, hosted build
evidence, and live publication metadata are under `artifacts/release-readiness-20261129/`.
The watcher change's independent November 24 review is retained under
`artifacts/opencode-temp-watch-20261124/review.md`; previous code/design reviews are reused
for unchanged inputs, not represented as newly executed reviews.

RR-REL-01 remains the unresolved publication gate: the existing publisher requires the
`release` environment/approval setup, `NUGET_API_KEY`, `SCRINIA_NUGET_OWNER`, and
`SCRINIA_NUGET_OWNERSHIP_CONFIRMED=scrinia:<owner>`. Current GitHub listings contain no
environments, repository secrets, or variables. The exact `v0.6.0` tag and explicit
publication authorization are still future release actions, not additional product tests.
The validated workflow/run pair to use after setup is revision
`f2c7d89bf10243eb8fd0df487defb7f9f536a0b9` and validation run `45639966839`.
Publication preflight must revalidate the downloaded artifact bytes and current destination.

RR-ADV-01 was refreshed using a restored metadata-only export of the exact candidate,
because the existing local restore graph referenced a previous checkout location.
The November 29 scan reports no known vulnerable NuGet packages in 19 projects, including
transitive dependencies. This is an advisory Windows restore-graph scan, not certification
of native payloads, every platform-specific graph, or unknown vulnerabilities.
No waiver, new release gate, production edit, commit, tag, or publication was made.

## Historical refresh — October 27: validated candidate and publication setup

The following statements apply to the October 27 candidate and observations only.

This refresh supersedes historical open-failure statements below. Candidate `96ebf91b6cef53c123d9f78edf0de188496c52b7` passed checks run `40520006933` and exact release validation run `40520007487`, including all three native lanes and aggregation. The paired report contains current results. Uncommitted benchmark development remains excluded, and live benchmark work remains paused.

RR-REL-01 now has an agreed stable version, exact source revision and validated artifacts. The inspected publication workflow still requires its existing `release` environment/approval configuration, `NUGET_API_KEY`, `SCRINIA_NUGET_OWNER`, and `SCRINIA_NUGET_OWNERSHIP_CONFIRMED=scrinia:<owner>`, plus an exact `v0.6.0` tag and explicit publication authorization. Check names/configuration only; do not expose secrets or infer account ownership from a missing public package. These are existing workflow requirements, not new code gates. Creating a tag or dispatching publication is outside assessment scope.

Current source tokens are recorded in `artifacts/review-remediation-20261027/readiness-evidence-20261027.json`. Read-only GitHub configuration and public NuGet metadata were refreshed, and the exact candidate dependency graph was scanned for known vulnerabilities. No release workflow/publisher changes since the previously validated baseline were needed. Reviews of the October 27 code changes and their regression tests are recorded in `docs/superpowers/plans/2026-10-27-confirmed-review-remediation.md`; no full reviewer workflow was rerun solely for this status assessment. Recheck external publication state immediately before release.

## Historical refresh — October 23: 0.6.0 release verification

The dated status below is retained as history. Its maintained verification recipes and
explicit scope decisions remain applicable unless superseded by the current gate table.

This section supersedes stale discovery statements below; historical requirement IDs and source
records are retained. The user authorized completing release checks and preparing 0.6.0, with
benchmark work paused and no publication. The clean validation candidate is recorded in the
paired assessment. Uncommitted benchmark development is excluded from that candidate.

- **RR-PKG-06 / RR-CI-02:** Native macOS functional verification comes from the approved
  [release remediation design](docs/superpowers/specs/2026-10-07-release-readiness-remediation-design.md)
  and [integration plan](docs/superpowers/plans/2026-10-07-release-readiness-d-integration.md),
  implemented by `.github/workflows/release-validation.yml`. The supported native lanes are
  `win-x64`, `linux-x64`, and `osx-arm64`. This tests packaging, extraction, loading, setup,
  MCP operation, update, immutability, and uninstall. **Apple Developer ID signing and
  notarization are not acceptance criteria in these checks.** Functional CI results do not
  establish Gatekeeper trust for downloaded unsigned archives. GitHub's `macos-15` ARM64
  runner can supply the native test environment; a personally owned Mac is not required.
- **RR-CI-03 / RR-PKG-01:** The maintained recipe is
  `pwsh -NoProfile -File scripts/release/Check-ReleaseContracts.ps1 -Root . -Configuration Release`.
  It checks exact skill-name parity, canonical version and actual server metadata, and exactly
  ten workspace plus ten shared tools. Separate MCP append tools have been removed.
- **RR-PKG-03 through RR-PKG-08:** Use the inspected
  `scripts/release/Validate-Release.ps1` on the matching native OS/architecture, with an exact
  clean commit, a new external output directory, and the same candidate NuGet package plus
  SHA-256 in every lane. It creates local artifacts and runs lifecycle tests; it does not
  publish them. The workflow's complete aggregate remains distinct from local evidence.
- **RR-REL-02:** The earlier archive/runtime hierarchy conflict was resolved in the approved
  remediation. Verified release bundles are installed explicitly by `scri setup` into the
  per-user version/RID hierarchy. The source bundle is preserved. This is a resolved contract;
  native execution still establishes each lane.
- **RR-REL-01:** The user selected stable `0.6.0`. Do not create or push a release tag, publish
  NuGet packages, or create a GitHub release during preparation. Exact tag/run/destination
  authorization is checked before eventual publication. A successful validation is not
  publication authorization.
- No mandatory live LongMemEval result or Apple certificate requirement was discovered.
  No native-platform gate has been waived by the user's question about certificate/Mac access.

Source freshness: relevant tracked workflows, manifests, production source, tests and docs are
fingerprinted in the current assessment evidence. The October 10 assessment may support
unchanged design/recovery review conclusions only when source comparison establishes that the
reviewed inputs remain applicable. Builds, package bytes, runtime checks, and advisory
responses are refreshed for the current candidate.

Review routing: `superpowers:requesting-code-review` supplies a bounded independent .NET review
of release fixtures and the persistence/integrity delta (RR-REC-02, RR-COMP-01).
`ux-polish-review` covers the new public MCP migration notes. Neither is claimed as a
whole-codebase review. Their reports and limitations accompany the assessment.

## Sources and reuse

For the December 2 refresh, the compared tracked-source token is `830818ce` against
`f2c7d89b`, with the pending benchmark development excluded from the release candidate.
The exact local build, suite, contract and native receipts are catalogued in the paired
report. The remaining source inventory is retained discovery knowledge, not a claim that
every historical reviewer or external source was rerun on December 2. Recheck relevant
inputs and external state before reusing a result.

The exact content tokens for inspected sources are in [source-inventory.csv](docs/reviews/release-readiness/2026-10-07/source-inventory.csv). The broader source/test candidate manifest is [candidate-files.csv](docs/reviews/release-readiness/2026-10-07/candidate-files.csv). These record SHA-256 of actual bytes, including dirty and untracked inputs, rather than relying on HEAD alone. Evidence under `docs/reviews/` and generated artifacts under `artifacts/` are ignored local files; preserve them with the assessment when transferring it. If absent, reread sources and rerun checks; do not assume their tokens or results.

| Source / locator | Authority and applicability | Requirement links |
| --- | --- | --- |
| `AGENTS.md`, Testing / Contributing / Pitfalls | Contributor build/test and persistence contracts | BLD-01, TST-01, REC-01, REC-02, DOC-02, API-01 |
| `Directory.Build.props`, `Directory.Build.targets` | Version and analyzer configuration | BLD-01, BLD-02, PKG-01 |
| `Scrinia.sln`, active `src/**/*.csproj`, `tests/**/*.csproj` | Actual release dependency/test topology and SDK item globs | BLD-01, TST-01, CI-01, PKG-01 through PKG-07 |
| `.github/workflows/ci.yml` | Configured CI build/test lanes | CI-01, CI-02, TST-01 |
| `.github/workflows/checks.yml` | Configured skill parity, version and XML documentation checks | CI-03, CI-04, PKG-01 |
| `.github/workflows/release.yml`, `publish.projects.tsv`, `publish.ps1`, `publish.sh` | Published release units and platform/native payload contract | PKG-03 through PKG-06, REL-01, REL-02 |
| `docs/superpowers/specs/2026-10-05-release-hardening-design.md` | Approved 0.6-line acceptance criteria, including clean checkout, warning-free compilation, test isolation, and bundled-plugin guidance | BLD-02, TST-02, CI-01, CI-02, DOC-01, REL-02 |
| `tests/Scrinia.Tests/PackageContentTests.cs`, `GlobalToolInstallTests.cs` | Executable package and isolated lifecycle acceptance | PKG-02, PKG-03, PKG-07 |
| `PackagingAndDocsMergeRetirementTests.cs`, `MergeRetirementAbsenceTests.cs` in the same test project | Explicit retirement/resource absence assertions | PKG-02, CI-03 |
| `tests/Scrinia.Plugin.Embeddings.Tests/xunit.runner.json` and home-mutating fixtures | Current process-environment isolation implementation | TST-02 |
| `NMP_SPEC.md`, `docs/security.md` | Mandatory encoding fields, integrity and configuration-recovery guarantees | COMP-01, REC-01, REC-02 |
| `docs/installation.md`, `docs/plugin-authoring.md`, `src/Scrinia/package-readme.md` | User-visible installation/package promises | DOC-01, PKG-02, PKG-07, REL-02 |
| `README.md`, `docs/getting-started.md`, `docs/cli-reference.md`, `docs/troubleshooting.md` | Supported public commands, skill inventory and recovery instructions | CI-03, DOC-02, API-01, ADV-02 |
| `CHANGELOG.md`, remote tag/package identity | Release identity and compatibility communication | REL-01 |
| Exact-SHA GitHub Actions/checks and branch rules | External candidate evidence; branch approval authority must be observed, never inferred | CI-02, REL-01 |

All abbreviated IDs above have the prefix `RR-`. Workflow configuration establishes a check, not a successful execution. Historical reviews and plans inform discovery but are not current execution evidence.

For drift discovery, inspect `git status --porcelain=v1 --untracked-files=all`, source hashes, and `rg --files --hidden` over `.github/`, active `docs/`, `src/`, `tests/`, `scripts/`, root manifests, release/runbook files, `AGENTS.md`, and configured reviewer skills. Exclude generated `bin/`, `obj/`, `.git/`, model/cache data, and historical archives from broad reads. Include new/untracked resources and C# files: SDK globs can compile/embed them. Do not treat an untracked retired directory as empty without inspecting it.

## Gates

Unless specified otherwise, run commands from the repository root. Prefix shell commands with `rtk`; `rtk proxy` preserves full evidence. Build/restore/pack/test/publish commands below write local caches and generated files. The inspected publish scripts create local trees; do not run workflow upload/push steps as assessment checks.

Each row is independently assessed. **Required** means an explicit project contract or acceptance criterion. **Candidate** means an unresolved potentially blocking applicability/identity decision. **Advisory** does not establish a release gate. No numerical readiness score is used.

| ID | Classification and observable criterion | Source / verification recipe | Evidence, freshness and reviewer |
| --- | --- | --- | --- |
| RR-BLD-01 | Required, all units: solution compiles | `AGENTS.md`; `dotnet build Scrinia.sln -c Release --no-incremental -v minimal` | Complete log, exit 0, SDK/OS and exact dirty candidate. Invalidate on source/config/dependency changes. Executor; release decision owner not designated. |
| RR-BLD-02 | Required, 0.6-line hardening: forced Release build emits zero warnings under the approved narrow suppression policy | Approved hardening spec, Analyzer policy / criterion 4; same forced build plus analyzer-config inspection | Full warning list and policy review; not an incremental build. Invalidate on analyzer/SDK/config/source changes. Executor. |
| RR-TST-01 | Required, all units: current default solution suite passes, including active Core/MCP, embeddings and retrieval lanes | `AGENTS.md`, CI; `dotnet test Scrinia.sln -c Release --no-restore --logger trx --results-directory <fresh-results>` after restore | Exit 0 and per-project passed/failed/skipped counts, reasons for skips. Compile failure is FAIL, not a test pass. LongRunningBenchmark is opt-in by csproj. Executor. |
| RR-TST-02 | Required, embeddings: home-mutating fixtures share the approved nonparallel collection; cross-process guard remains | Hardening spec, Process-wide test environment; inspect `SCRINIA_HOME`, collection declarations and runner settings, then run embeddings suite | Source structure plus runtime test result; preserve concurrent calls inside cold-start test. Invalidate on fixture/config changes. Scoped .NET review + executor. |
| RR-CI-01 | Required: every CI test target is present in the tracked candidate | Hardening criterion 1; compare workflow targets with `git ls-files` and solution; run actual lanes after repair | Tracked topology and clean-checkout execution. Local leftovers cannot satisfy this. Pipeline reviewer. |
| RR-CI-02 | Required: final active gates pass from a fresh clean release checkout | Hardening Verification section; repeat build/tests/package checks in clean checkout of finalized candidate | Candidate identity plus fresh clean log or matching Actions evidence. Recheck live Actions/checks/rules every assessment. Current dirty-tree tests cannot satisfy it. Executor; signoff owner unknown. |
| RR-CI-03 | Required: seven shipped skills match both documented skill tables | `checks.yml`; `pwsh -NoProfile -File scripts/release/Check-ReleaseContracts.ps1 -Root . -Configuration Release` | Exact names across disk, built resources/guide and documented tables; no retired resource. Invalidate on prompts/docs/resource globs. Docs reviewer + executor. |
| RR-CI-04 | Required configured check: XML documentation build job succeeds | `checks.yml`; `dotnet build Scrinia.sln -c Release -warnaserror:CS1591` | Exact job result. This command alone does not prove complete XML-documentation coverage if emission is disabled. Executor. |
| RR-PKG-01 | Required: version single-sourced; package is `scrinia`, sole tool command `scri` | Shared props, CLI csproj, version-single-source job; inspect evaluated properties, scan source csproj for duplicate Version, inspect tool settings in package | Actual version/metadata and resource-independent package identity. Invalidate on props/project/package changes. Pipeline reviewer + executor. |
| RR-PKG-02 | Required: immutable managed/offline tool payload excludes retired Merge, native Vulkan assets, models and workspace data; only approved prompts ship | PackageContentTests, retirement tests, installation contract; run those tests and inspect freshly packed ZIP/embedded resources | Package hash, entry/resource listing and exact acceptance tests. A successful pack alone is insufficient. Pipeline/docs reviewers + executor. |
| RR-PKG-03 | Required: host NuGet package can be created | `release.yml`; `dotnet pack src/Scrinia/Scrinia.csproj -c Release --no-restore -o <fresh-local-feed>` | Exit 0 and package hash/metadata. Does not publish. Invalidate on all package inputs. Executor. |
| RR-PKG-04 | Required, Windows: local trimmed host/plugin release trees build and native DLL hashes match Vulkan package source | `publish.projects.tsv`, publishers and `scripts/release/Validate-Release.ps1 -Rid win-x64`; use the exact clean candidate, a fresh output root and retained package identity | Exit 0, no trim diagnostics, host/plugin hashes and native hash verification. Archive upload is separate. Executor on Windows. |
| RR-PKG-05 | Required, Linux: plain and embeddings archives pass native-platform publish/archive checks | Native `scripts/release/Validate-Release.ps1 -Rid linux-x64`; inspect required parameters and supply the same candidate package/hash used by other lanes | Native Linux logs/archive hashes/native package comparison. No Windows substitution. Refresh with artifact inputs. Native runner owner unknown. |
| RR-PKG-06 | Required, macOS: plain and embeddings archives pass validation with the approved CPU/Metal payload | Native `scripts/release/Validate-Release.ps1 -Rid osx-arm64`; inspect required parameters and supply the same candidate package/hash used by other lanes | Native macOS logs and executable/native inventory. Successful platform execution is required for PASS; signing/notarization is outside this functional criterion. Pipeline reviewer + native runner. |
| RR-PKG-07 | Required: isolated tool install/update/uninstall and both stdio handshakes preserve package immutability | Maintained `Validate-Release.ps1` package/extracted lifecycle on the native runner; `GlobalToolInstallTests.cs` supplies additional regression coverage | Full lifecycle/package-tree checks. Basic install/help/memory smoke supplies partial evidence only. Isolate workspace/home/tool-path and record platform coverage. Executor. |
| RR-PKG-08 | Required, Windows: plain and embeddings ZIPs extract with the required executables and matching Vulkan native payload | `release-validation.yml` and native `Validate-Release.ps1 -Rid win-x64` archive/extraction stages | Archive hashes, extracted paths and native hash comparison in the maintained lane receipt. Invalidate on publisher, workflow or payload changes. Executor on Windows. |
| RR-DOC-01 | Required: supported plugin installation instructions use the bundled RID asset and yield discoverable runtime hierarchy | Hardening criterion 2; inspect living install/plugin/package docs, validate procedure with fresh `SCRINIA_HOME`; `PluginDiscoveryDiagnosticTests` after build | No standalone plugin tool command; actual installed asset discovery. Historical planning text is excluded. Docs/pipeline review. |
| RR-DOC-02 | Required: recovery guidance preserves uncertain evidence and accurately distinguishes transaction recovery from agent context restore | `AGENTS.md` Pitfalls; compare security/troubleshooting/CLI reference against supported recovery behavior | Scoped documentation review; separate from runtime REC gates. Invalidate on recovery/CLI/doc changes. Docs reviewer. |
| RR-REC-01 | Required: failed tracking/configuration compensation preserves evidence for deterministic recovery | `docs/security.md` Configuration and tracking; `LegacyMigrationState` Set/Migrate/Recover review and existing tests plus targeted fault injection | Exercise post-replacement failure and failed compensation; evidence must survive uncertainty. Use disposable data only. .NET code-review and executor. |
| RR-REC-02 | Required: bundle/file-entity recovery satisfies admission, bounded evidence, atomicity and retention contracts | `AGENTS.md` Pitfalls, security bundle/recovery sections; current default suite plus scoped recovery review | Successful relevant tests on candidate; explicitly include caller/admission coverage. Old worktree results need input/environment identity before reuse. .NET reviewer + executor. |
| RR-COMP-01 | Required: mandatory NMP/2 byte count/CRC metadata are validated and mismatches refuse decoding | `NMP_SPEC.md` Header, `docs/security.md` Integrity; Nmp2 tests and targeted valid/malformed header probes | LF/CRLF roundtrip and zero/malformed length/CRC refusal; preserve valid empty artifacts. Invalidate on encoder/decoder/bundle changes. .NET reviewer. |
| RR-API-01 | Required: supported server transports remain local stdio; no retired HTTP/remote CLI release surface | `AGENTS.md` supported-surface contract; inspect Program/serve registrations, solution and release manifest | Static registration/package scope evidence, with runtime handshakes assessed separately in PKG-07. Shared serve is also local stdio. Docs/pipeline reviewer. |
| RR-REL-01 | Candidate publication gate: stable 0.6.0 source, tag, channel, destination authority and immutable artifact identity are consistent | Shared Version, changelog, publication workflow and preflight; query exact candidate, validated aggregate, environment/approval setup, credential availability, ownership and destination before release | Stable 0.6.0 is agreed. Resolve remaining publication inputs for the final source; never infer ownership from package absence or expose secret values. Tagging/publishing requires explicit authorization. |
| RR-REL-02 | Resolved candidate contract: explicit setup installs a verified bundled plugin into the per-user version/RID hierarchy and preserves the source bundle | Approved October remediation, current publishers/runtime/setup guidance; inspect the bundle and execute native setup through `Validate-Release.ps1` | The former archive/runtime layout conflict is resolved. Revalidate installation per native lane and invalidate on layout/setup changes; do not reopen the resolved decision solely because a new candidate needs validation. |
| RR-ADV-01 | Advisory: check current known NuGet vulnerabilities | No project vulnerability threshold discovered; `dotnet list Scrinia.sln package --vulnerable --include-transitive --format json --no-restore` | Full result, sources, date and dependency graph. Refresh each assessment; does not assess native binaries or unknown vulnerabilities. Executor. |
| RR-ADV-02 | Advisory: remaining living-doc accuracy and release automation ergonomics | README/security/agent-doc review, workflow dependencies | Concrete discrepancies and original severity, separate from explicit DOC-01 gate. Docs/pipeline reviewers. |
| RR-ADV-03 | Advisory: CRLF chunk scanning retains intended linear behavior | `Nmp2Strategy.ExtractChunkSections` comment/implementation; bounded complexity review, optional measured scaling experiment | Explain mechanism; do not invent latency threshold or claim benchmark execution. .NET reviewer. |

## Reviewer routing

Discover these skills from the current catalog; never assume a personal filesystem path is portable. Exact installed SHA-256 tokens are in [reviewer-inventory.csv](docs/reviews/release-readiness/2026-10-07/reviewer-inventory.csv). Rediscover/reread when tokens or availability change.

| Reviewer | Requirements | Actual mode, prerequisites and effects | Output / limits |
| --- | --- | --- | --- |
| `release-readiness` | Entire map and verdict | Full invoked workflow; inspect/read, safe local checks, write map/report; no fixes/commits/releases | This map and paired report. No mandatory external reviewer was discovered. |
| `code-review`, specialized .NET reviewer | REC-01, REC-02, COMP-01, ADV-03 | Full rubric applied to bounded owners: correctness, security, performance, maintainability; >=80% confidence; read-only production source | Findings/evidence in report; isolated probe files only under generated artifacts. No whole-repository approval. |
| `design-review` | DOC-01, DOC-02, API-01, PKG-02, REL-02, ADV-02 | **Adapted** public-contract/usability criteria, explicitly not the full cartography/sweep/deep-dive workflow | Bounded docs/resource review; no broad design verdict. |
| Direct release-pipeline reviewer | CI-01, CI-02, PKG/REL gates | Read-only workflows/manifests/evaluated MSBuild/GitHub queries; root runs packaging | Source findings and external evidence; native Linux/macOS execution still required. |
| `superpowers:verification-before-completion` | Executed build/test/package claims | Fresh command logs and exit codes; no source mutation | Execution evidence; configuration is never counted as execution. |

GSD artifacts are historical/discovery evidence here; no GSD initialization, phase completion, ship workflow, or fix pipeline was invoked. No security certification, whole-codebase review, real-GPU validation, or performance certification is implied.

## Decisions, conflicts and next assessment

The October 7 discovery notes below preserve the original questions and conflicts.
Their claims of incomplete implementation, stale instructions or open findings are not
current findings: the dated remediation and later assessments supersede them. Current
decisions are stable 0.6.0, all three native release units, explicit bundled-plugin setup,
no mandatory live benchmark or Apple signing gate, and no waivers. The December 2 scope
authorizes documentation cleanup and evidence reuse, not new release execution or publication.

- **2026-10-07, user decision:** current checkout, all release units. Dirty/untracked files are included. Old isolated-worktree green results do not override current failures.
- **No waivers or accepted exceptions exist.** No release approver/waiver authority was identified. A reviewer cannot waive a project gate.
- The approved hardening spec is a required acceptance source for the 0.6 line, even though implementation is incomplete. Its archive-layout conflict is retained separately as RR-REL-02 for an explicit decision.
- `AGENTS.md` says skill/doc parity is not enforced; an actual `checks.yml` job now exists. Retain the configured parity gate and report the stale note. The XML job is not proof of complete API documentation coverage.
- `AGENTS.md` says only `scri serve`; active code and installation contracts also include local `scri shared serve`. Include both stdio servers, exclude HTTP.
- The old parked restore-journal note must be checked against current code/tests; it is not proof of an open defect. The current tracking transaction finding has independent fresh evidence.
- No universal benchmark, accessibility, hosted-service operations, or approval checklist is added. Long-running benchmarks remain opt-in. Retired web surfaces do not activate UI/accessibility release gates.

Next run:

1. Capture requested candidate/tag/channel, HEAD, dirty/untracked state, SDK/OS, package identity and baseline. Preserve this assessment before replacing its evidence.
2. Compare source/reviewer tokens; discover new/removed release policies, scripts, projects and embedded resources. Refresh only affected requirements while retaining IDs and human decisions.
3. Recheck source/topology and the isolated recovery/encoding probes first. After authorized remediation, run forced Release build and current solution tests; run focused package/lifecycle/recovery checks only once build succeeds.
4. Pack the host and run inspected local publishers on all three native runners; inspect payloads and execute archive validation without upload. Validate the resolved plugin installation contract.
5. Run configured parity/version/XML checks; finalize a clean candidate and repeat the required final gate. Query exact-SHA CI/rules and current dependency advisory data; finalize version/tag/channel separately from assessment.
6. Reuse evidence only for identical relevant inputs, artifact identity, environment and requirements. Always refresh external CI/approvals/advisories. If logs/manifests are missing, mark UNKNOWN and rerun; do not reuse old pass counts by date or HEAD alone.
7. Give every row PASS, FAIL, UNKNOWN, WAIVED or N/A. N/A needs a scope reason; a waiver needs an authorized owner, reason, scope, conditions and revalidation trigger. Any unwaived required FAIL means NOT READY; unresolved potentially blocking requirements prevent READY even after failures clear.


## Historical status reconciliation — 2026-10-23

The user paused benchmark work and asked whether release readiness otherwise remained established. LongMemEval efficacy results are not an existing required release gate; pausing them grants no waiver of packaging/platform/CI gates. The user previously selected stable 0.6.0 and bundled plugin installation through scri setup. Preserve those decisions rather than reopening them.

The original map/assessment predates completed remediation. A retained October 10 final assessment recorded 24 PASS and 3 UNKNOWN (RR-CI-02, RR-PKG-06, RR-REL-01) for its exact older candidate. Reconcile that evidence before treating original failures as open defects. Current checkout release readiness remains UNVERIFIED pending current-candidate validation; see the dated partial status at the top of RELEASE-READINESS.md. No native macOS or current remote release evidence was obtained in this status check.
