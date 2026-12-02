# Release Hardening Implementation Plan

> Historical plan, preserved during repository cleanup on 2026-12-02. The original
> instructions, status statements and unchecked tasks below record the plan at its
> stated date; they are not a current work queue, completion evidence, or authorization
> to execute it. Consult the current release assessment and later implementation history
> before reusing any proposed step.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (- [ ]) syntax for tracking.

**Goal:** Make the 0.6 release candidate reproducible by correcting its CI and bundled-plugin contracts, removing the SCRINIA_HOME test race, and making a forced Release build warning-free.

**Architecture:** Keep the production runtime and public IMemoryStore API unchanged. Repair release contracts through existing source-as-contract tests, put all embeddings tests that depend on the process-wide home in one non-parallel xUnit collection, and use scoped analyzer policy only for intentionally test-shaped diagnostics. Resolve every remaining diagnostic in source rather than weakening the production warnings-as-errors boundary.

**Tech Stack:** .NET 10, xUnit v3, FluentAssertions, Roslyn/.NET analyzers, GitHub Actions, PowerShell/Bash publish scripts.

**Spec:** docs/superpowers/specs/2026-10-05-release-hardening-design.md

## Global Constraints

- Do not change IMemoryStore or start its deferred API split.
- Do not reintroduce a merge project, merge CI lane, HTTP/REST surface, or remote CLI mode.
- The embeddings executable is bundled at plugins/scri-plugin-embeddings/<version>/<rid>/; it is not a standalone NuGet global tool.
- Keep production projects warnings-as-errors; scope only CA1707, xUnit1030, and xUnit1031 out of test/benchmark source.
- Preserve historical planning/specification artifacts and user-owned dirty worktree changes. Stage explicit files only; never use git add .
- Do not publish packages or release artifacts during implementation.

## Review Focus

- A deleted test project must never remain a required CI target; Task 1 pins the active CI lane list to current projects.
- User-facing docs must not advertise an unsupported plugin installation command; Task 1 searches every current product document for it.
- SCRINIA_HOME setup and teardown must not overlap plugin initialization; Task 2 runs the real concurrent cold-start test in the shared collection.
- Test-only analyzer suppression must not silence production diagnostics; Task 3 confirms production still builds with warnings treated as errors.
- Incremental outputs must not mask diagnostics; Task 4 uses --no-incremental from a fresh checkout.

## File Structure

- Modify .github/workflows/ci.yml — remove the retired merge test lane.
- Modify README.md, docs/installation.md, docs/security.md, docs/plugin-authoring.md, and src/Scrinia/package-readme.md — describe the bundled embeddings asset rather than a plugin global tool.
- Modify tests/Scrinia.Tests/PackagingAndDocsMergeRetirementTests.cs and tests/Scrinia.Tests/PluginDiscoveryDiagnosticTests.cs — make CI topology and bundled-plugin documentation executable contracts.
- Create tests/Scrinia.Plugin.Embeddings.Tests/ProcessEnvironmentCollection.cs — one non-parallel collection definition for all tests touching SCRINIA_HOME.
- Modify tests/Scrinia.Plugin.Embeddings.Tests/EmbeddingsPluginCliTests.cs, EmbeddingsPluginInitTests.cs, and ModelDownloadIntegrityTests.cs — join that shared collection.
- Create .editorconfig — test/benchmark-only analyzer severities for intentional naming/xUnit patterns.
- Modify only analyzer-reported test and benchmark source files — fix all diagnostics remaining after the three approved suppressions.

### Task 1: Repair the CI and bundled-plugin contract

**Files:**

- Modify: .github/workflows/ci.yml:20-30
- Modify: README.md:136-147
- Modify: docs/installation.md:53-102
- Modify: docs/security.md:126-140
- Modify: docs/plugin-authoring.md:17-31
- Modify: src/Scrinia/package-readme.md:50-77
- Modify: tests/Scrinia.Tests/PackagingAndDocsMergeRetirementTests.cs:26-41
- Modify: tests/Scrinia.Tests/PluginDiscoveryDiagnosticTests.cs:214-323

**Interfaces:**

- Consumes: the current solution projects and the manifest-driven host release layout.
- Produces: a CI workflow that tests only extant projects and docs that promise only bundled plugin discovery.

- [ ] **Step 1: Write failing contract assertions for CI and product documentation**

In PackagingAndDocsMergeRetirementTests, add a fact that reads .github/workflows/ci.yml and asserts it contains the three current test project paths and does not contain Scrinia.Merge.Tests. In PluginDiscoveryDiagnosticTests, replace assertions for “separately installed” with assertions that the owned current docs contain plugins/scri-plugin-embeddings/<version>/<rid>/ and do not contain the exact standalone install command.

~~~
ci.Should().Contain("tests/Scrinia.Tests/");
ci.Should().Contain("tests/Scrinia.Plugin.Embeddings.Tests/");
ci.Should().Contain("tests/Scrinia.Retrieval.Benchmarks.Tests/");
ci.Should().NotContain("Scrinia.Merge.Tests");

allCurrentDocs.Should().NotContain(
    "dotnet tool install --global --add-source <local-feed> scri-plugin-embeddings");
~~~

- [ ] **Step 2: Run the new tests to verify they fail**

Run:

~~~
dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~PackagingAndDocsMergeRetirementTests|FullyQualifiedName~PluginDiscoveryDiagnosticTests"
~~~

Expected: FAIL because CI still names Scrinia.Merge.Tests and current docs promise dotnet tool install for the plugin.

- [ ] **Step 3: Make the minimum contract edits**

Remove only the Test (Scrinia.Merge.Tests) step from ci.yml. Rewrite current product documentation to say that the Vulkan/embeddings executable and its managed/native payload are included in a host release archive beneath plugins/scri-plugin-embeddings/<version>/<rid>/; keep model data under SCRINIA_HOME/models. Delete the standalone dotnet tool install snippet and do not add tool-pack metadata to the plugin project.

Update the two test classes so their owned-document list includes every edited current product document and their expected wording matches bundled delivery.

- [ ] **Step 4: Run focused contract tests**

Run:

~~~
dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~PackagingAndDocsMergeRetirementTests|FullyQualifiedName~PluginDiscoveryDiagnosticTests|FullyQualifiedName~PublishManifestTests"
~~~

Expected: PASS, including existing assertions that release publishing places the plugin beneath plugins/scri-plugin-embeddings.

- [ ] **Step 5: Commit the contract repair**

~~~
git add -- .github/workflows/ci.yml README.md docs/installation.md docs/security.md docs/plugin-authoring.md src/Scrinia/package-readme.md tests/Scrinia.Tests/PackagingAndDocsMergeRetirementTests.cs tests/Scrinia.Tests/PluginDiscoveryDiagnosticTests.cs
git commit -m "fix: align release contracts with bundled plugin delivery"
~~~

### Task 2: Serialize process-wide embeddings test state

**Files:**

- Create: tests/Scrinia.Plugin.Embeddings.Tests/ProcessEnvironmentCollection.cs
- Modify: tests/Scrinia.Plugin.Embeddings.Tests/EmbeddingsPluginCliTests.cs:15
- Modify: tests/Scrinia.Plugin.Embeddings.Tests/EmbeddingsPluginInitTests.cs:26
- Modify: tests/Scrinia.Plugin.Embeddings.Tests/ModelDownloadIntegrityTests.cs:25

**Interfaces:**

- Consumes: xUnit Collection, CollectionDefinition, EnvironmentVariableScope, and ProcessEnvironmentLock.
- Produces: ProcessEnvironmentCollection.Name, a collection name shared by every embeddings test class that reads or writes SCRINIA_HOME.

- [ ] **Step 1: Add the shared collection definition and apply it to all three classes**

Create the collection definition with disabled parallelization and mark every class that accesses the process-wide resolver with it. Rename the model-download collection usage rather than maintaining two collections with overlapping environment ownership.

~~~
namespace Scrinia.Plugin.Embeddings.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection
{
    public const string Name = "ProcessEnvironment";
}

[Collection(ProcessEnvironmentCollection.Name)]
public sealed class ModelDownloadIntegrityTests : IDisposable
~~~

- [ ] **Step 2: Run the embeddings project before accepting the change**

Run:

~~~
dotnet test tests/Scrinia.Plugin.Embeddings.Tests/Scrinia.Plugin.Embeddings.Tests.csproj -c Release --no-restore
~~~

Expected: PASS; the existing concurrent cold-start test still makes 32 simultaneous calls inside one plugin instance, while unrelated test classes no longer overlap its home-directory resolution.

- [ ] **Step 3: Run the solution test lane to prove cross-class isolation**

Run:

~~~
dotnet test Scrinia.sln -c Release --no-restore --no-build
~~~

Expected: the former DirectoryNotFoundException from ComputeScoresAsync_ConcurrentColdStart_CompletesWithoutRaceExceptions does not occur. If a local retired empty merge directory still fails MergeRetirementAbsenceTests, record it as worktree contamination and repeat this verification in Task 4’s clean checkout.

- [ ] **Step 4: Commit the test-isolation repair**

~~~
git add -- tests/Scrinia.Plugin.Embeddings.Tests/ProcessEnvironmentCollection.cs tests/Scrinia.Plugin.Embeddings.Tests/EmbeddingsPluginCliTests.cs tests/Scrinia.Plugin.Embeddings.Tests/EmbeddingsPluginInitTests.cs tests/Scrinia.Plugin.Embeddings.Tests/ModelDownloadIntegrityTests.cs
git commit -m "test: serialize process-wide embeddings environment access"
~~~

### Task 3: Establish narrow test analyzer policy and remove actionable diagnostics

**Files:**

- Create: .editorconfig
- Modify: analyzer-reported source under tests/Scrinia.Tests/, tests/Scrinia.Plugin.Embeddings.Tests/, tests/Scrinia.Retrieval.Benchmarks.Tests/, tests/Scrinia.Benchmarks/, and benchmarks/Scrinia.Retrieval.Benchmarks/

**Interfaces:**

- Consumes: the root Directory.Build.props production warnings-as-errors condition and Roslyn analyzer IDs.
- Produces: test/benchmark convention suppressions limited to CA1707, xUnit1030, and xUnit1031; no production analyzer severity override.

- [ ] **Step 1: Add a failing forced-build baseline command**

Run and save the diagnostic-code summary in the task notes before changing source:

~~~
dotnet build Scrinia.sln -c Release --no-restore --no-incremental -warnaserror:CS1591
~~~

Expected: release-readiness failure with warnings dominated by CA1707, followed by CA1866, CA1861, nullability, disposal, cancellation, and other analyzer findings.

- [ ] **Step 2: Add only the approved directory-scoped suppressions**

Create a root .editorconfig with separate tests/**/*.cs and benchmarks/**/*.cs sections. Do not add a global section that affects src/.

~~~
root = true

[tests/**/*.cs]
dotnet_diagnostic.CA1707.severity = none
dotnet_diagnostic.xUnit1030.severity = none
dotnet_diagnostic.xUnit1031.severity = none

[benchmarks/**/*.cs]
dotnet_diagnostic.CA1707.severity = none
dotnet_diagnostic.xUnit1030.severity = none
dotnet_diagnostic.xUnit1031.severity = none
~~~

- [ ] **Step 3: Apply mechanical analyzer fixes, then resolve residual warnings by category**

Run the analyzer fixer first:

~~~
dotnet format analyzers Scrinia.sln --no-restore --severity info
dotnet build Scrinia.sln -c Release --no-restore --no-incremental -warnaserror:CS1591
~~~

For diagnostics left after formatting, make the smallest source fix rather than adding a category-wide suppression:

~~~
// CA1866: use the char overload.
bool startsWithSlash = value.StartsWith('/');

// CA1861: share a constant fixture without allocating it per call.
private static readonly string[] ExpectedNames = ["agent", "skill"];

// Nullable flows: make the assertion and subsequent value flow explicit.
result.Should().NotBeNull();
Use(result!);
~~~

Resolve IDisposable ownership (CA1001/CA1816), forwarded cancellation (CA2016), ignored results (CA1806), platform guards (CA1416), and every remaining compiler warning at the exact reported site. If a test fixture has a diagnostic that is provably inapplicable, add a local SuppressMessage with a justification that names the fixture behavior; do not extend .editorconfig beyond the three approved IDs.

- [ ] **Step 4: Verify the analyzer boundary**

Run:

~~~
dotnet build Scrinia.sln -c Release --no-restore --no-incremental -warnaserror:CS1591
dotnet build src/Scrinia/Scrinia.csproj -c Release --no-restore --no-incremental
~~~

Expected: both commands succeed with zero warnings and zero errors; the production-only build proves test suppressions did not weaken the shipping boundary.

- [ ] **Step 5: Commit analyzer configuration and source fixes**

~~~
git status --short
git add -- .editorconfig tests/Scrinia.Tests tests/Scrinia.Plugin.Embeddings.Tests tests/Scrinia.Retrieval.Benchmarks.Tests tests/Scrinia.Benchmarks benchmarks/Scrinia.Retrieval.Benchmarks
git commit -m "build: clear actionable test and benchmark diagnostics"
~~~

Before committing, remove any staged file that predates this task or is unrelated to the analyzer fixes; do not stage generated .scrinia, reports, or local configuration.

### Task 4: Verify the release candidate from a clean checkout

**Files:**

- No source changes expected.

**Interfaces:**

- Consumes: the committed contract, test-isolation, and analyzer changes plus the existing publish.projects.tsv, publish.ps1, and publish.sh release tooling.
- Produces: reproducible verification evidence for the release candidate; no published external artifacts.

- [ ] **Step 1: Create an isolated clean checkout at the implementation branch HEAD**

Use the repository’s approved worktree workflow at execution time. Do not copy uncommitted files from the current checkout. Confirm the clean checkout has no src/Scrinia.Merge/ or tests/Scrinia.Merge.Tests/ directory and that git status --short is empty before testing.

- [ ] **Step 2: Run the exact CI build and test lanes**

Run:

~~~
dotnet restore Scrinia.sln
dotnet build Scrinia.sln -c Release --no-restore --no-incremental -warnaserror:CS1591
dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --no-build --no-restore
dotnet test tests/Scrinia.Plugin.Embeddings.Tests/Scrinia.Plugin.Embeddings.Tests.csproj -c Release --no-build --no-restore
dotnet test tests/Scrinia.Retrieval.Benchmarks.Tests/Scrinia.Retrieval.Benchmarks.Tests.csproj -c Release --no-build --no-restore
~~~

Expected: all current CI lanes pass with no warnings; there is no retired merge-project invocation and no SCRINIA_HOME race.

- [ ] **Step 3: Verify package and publish layouts without publishing**

Run to newly created temporary directories:

~~~
dotnet pack src/Scrinia/Scrinia.csproj -c Release --no-restore -o <temp-pack-dir>
dotnet publish src/Scrinia/Scrinia.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:PublishTrimmed=true -p:SuppressTrimAnalysisWarnings=false -p:TreatWarningsAsErrors=true --no-restore -o <temp-host-dir>
dotnet publish src/Scrinia.Plugin.Embeddings.Cli/Scrinia.Plugin.Embeddings.Cli.csproj -c Release -r win-x64 --no-restore -o <temp-plugin-dir>
~~~

Expected: host package creation succeeds, the trimmed host publish has no trim diagnostics, and the plugin publish contains scri-plugin-embeddings plus required native payload. Run the existing publish-manifest tests to confirm release archives nest that payload under plugins/scri-plugin-embeddings.

- [ ] **Step 4: Record evidence and commit only if verification introduced a deliberate tracked change**

Do not commit generated publish output, test results, .scrinia state, or local configuration. If no source/test/docs changes were needed, Task 3 remains the final implementation commit. If a test assertion changed as part of verification, stage that explicit file and commit it separately with a message describing the corrected release gate.
