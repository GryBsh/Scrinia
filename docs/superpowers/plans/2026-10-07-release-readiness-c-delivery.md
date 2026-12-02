# Embeddings Release Delivery Implementation Plan

> Historical plan, preserved during repository cleanup on 2026-12-02. The original
> instructions, status statements and unchecked tasks below record the plan at its
> stated date; they are not a current work queue, completion evidence, or authorization
> to execute it. Consult the current release assessment and later implementation history
> before reusing any proposed step.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Produce validated version/RID embeddings bundles and install them through `scri setup` without modifying release sources or overwriting existing installations.

**Architecture:** One checked-in native payload policy drives both publishers and the host's bounded manifest validation. A small build-only .NET utility stages the platform payload, so the Bash publisher gains no Python/PowerShell dependency. A CLI-local installer publishes immutable RID directories before a separate configuration/model stage.

**Tech Stack:** .NET 10, C#, source-generated JSON, existing FileLock/DurableFile, PowerShell and Bash publishers, xUnit.

**Spec:** [Approved design §6](../specs/2026-10-07-release-readiness-remediation-design.md); [coordinator](2026-10-07-release-readiness-remediation.md). Tasks 9–11 require A; Task 12 also requires Task 6.

## Global Constraints

- Version **0.6.0** is evaluated from `Directory.Build.props`; no publisher-owned version literal.
- Bundle root has `scri[.exe]`, `embeddings-bundle.json` and `plugins/scri-plugin-embeddings/0.6.0/<rid>/`. Plain archive contains the host only. NuGet remains managed-only.
- Manifest version **1**, maximum **64 KiB**, **32** records, **512 MiB** per file, **1 GiB** total. Fixed plugin ID, exact RID and host version after informational metadata removal.
- Windows/Linux have six native files, macOS eight, plus one separate executable. Five Vulkan files come from backend package **0.25.0**; CPU provenance is checked separately.
- Source stays unchanged. Existing identical payload is success; same identity with different payload is conflict. Preserve `state/`, other versions and all unknown destinations.
- Installation uses `UserHome.Resolve()`. No environment mutation, executable-relative runtime fallback, implicit serve installation or standalone embeddings NuGet tool.
- New JSON types use `CliJsonContext`; build-only tooling uses its own generated context or writes with `Utf8JsonWriter`.

## Review Focus

1. A publisher adds a PDB or silently picks the wrong CPU/Vulkan file — Task 9 exact allowlist and package hashes reject it.
2. A valid-looking manifest contains duplicate/path-escaping/oversized records or source changes during copy — Tasks 10–11 refuse before publication.
3. Existing state, concurrent installs and uncertain post-rename durability — Task 11 preserves payload and serializes outcomes.
4. An environment override defeats activation after copying — Task 12 detects conflicts before mutation and never changes the environment.
5. The old migration marker or a genuine legacy tree coexists with a new bundle — Task 12 keeps migration separate and leaves the new source intact.

---

## File map

Task 9 creates `release/embeddings-payloads.json`, build-only `tools/Scrinia.ReleaseTools/{Scrinia.ReleaseTools.csproj,Program.cs,EmbeddingsBundleStager.cs}` and corresponding staging tests in the existing core/CLI test project. Task 10 creates CLI `Commands/{EmbeddingsBundlePolicy,EmbeddingsBundleManifest}.cs`; Task 11 creates `Commands/EmbeddingsBundleInstaller.cs`; Task 12 edits setup flow. Do not combine bundle install logic with the existing 700-line setup file. `Scrinia.csproj` embeds the shared policy with an explicit stable resource name.

### Task 9: Stage exact native payloads and versioned manifests in both publishers

**Files:** Create the policy/build-tool files above; modify `Scrinia.sln`, `publish.ps1`, `publish.sh`, `publish.projects.tsv`; extend `tests/Scrinia.Tests/PublishManifestTests.cs`; create `tests/Scrinia.Tests/EmbeddingsBundleStagingTests.cs`.

**Interfaces:** Build-only command:

```text
dotnet run --project tools/Scrinia.ReleaseTools -c Release -- stage-embeddings --raw <raw-plugin-publish-dir> --root <release-root> --rid <rid> --version <evaluated-version> --nuget-root <resolved-package-root> --policy release/embeddings-payloads.json
```

Inputs are existing directories and evaluated version; outputs are the exact nested payload and root manifest. Exit 0 means complete staging/hash verification; any failure is nonzero and leaves no final manifest claiming completeness. `EmbeddingsBundleStager.Stage(string raw, string root, string rid, string version, string nugetRoot, string policyPath) -> void` owns this command. Build-tool project is `net10.0`, `OutputType=Exe`, `IsPackable=false`; it is not a new shipped release unit.

- [ ] Write policy as a JSON object keyed by exact RID; each entry includes `executable` and `nativeFiles` records with `name`, `package`, `packageVersion`, `packageRelativePath`. The restored graph confirms CPU package `llamasharp.backend.cpu/0.25.0`. Select its conservative `runtimes/win-x64/native/noavx/ggml-cpu.dll` and `runtimes/linux-x64/native/noavx/libggml-cpu.so` for the extra CPU dependency; all eight macOS files come from `runtimes/osx-arm64/native/`. The five Vulkan files come from `llamasharp.backend.vulkan.windows/0.25.0/runtimes/win-x64/native/vulkan/` or the corresponding `.linux` package and `linux-x64` path. These package paths were inspected during planning; recheck them against the restored candidate, and require Task 14's native-load tests before accepting the selection. Do not copy whichever duplicate wins publish. The initial exact filename sets are:

```json
{
  "win-x64": ["ggml-base.dll", "ggml-cpu.dll", "ggml-vulkan.dll", "ggml.dll", "llama.dll", "mtmd.dll"],
  "linux-x64": ["libggml-base.so", "libggml-cpu.so", "libggml-vulkan.so", "libggml.so", "libllama.so", "libmtmd.so"],
  "osx-arm64": ["ggml-metal.metal", "libggml-base.dylib", "libggml-blas.dylib", "libggml-cpu.dylib", "libggml-metal.dylib", "libggml.dylib", "libllama.dylib", "libmtmd.dylib"]
}
```

- [ ] Add artifact tests using a fixture raw directory with the executable, all approved names and an extra PDB. Invoke the real staging command, assert the manifest and nested directory exist, exactly approved payload appears, PDB is excluded and each SHA/length matches the source package or executable. Remove one approved package native and assert nonzero with no complete manifest. Use a fake package directory with distinct CPU/Vulkan bytes to catch accidental source substitution.

```csharp
// In the artifact test, after a real successful stage process:
using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifestPath));
Assert.Equal(1, manifest.RootElement.GetProperty("version").GetInt32());
Assert.Equal("scri-plugin-embeddings", manifest.RootElement.GetProperty("plugin").GetString());
Assert.Equal(expectedVersion, manifest.RootElement.GetProperty("pluginVersion").GetString());
Assert.Equal(expectedRid, manifest.RootElement.GetProperty("rid").GetString());
Assert.Equal(expectedFileNames.Order(), Directory.GetFiles(payloadPath).Select(Path.GetFileName).Order());
```

- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter "FullyQualifiedName~EmbeddingsBundleStagingTests|FullyQualifiedName~PublishManifestTests"`; initial red: nested version/RID manifest contract missing.
- [ ] Implement staging by copying executable from raw output and native files from their explicit package sources. Enforce all size/count limits before output publication, hash while streaming, preserve Unix executable mode, reject unexpected links, and enumerate the final exact inventory. Manifest schema is `{version:1,plugin:"scri-plugin-embeddings",pluginVersion:<version>,rid:<rid>,files:[{name,length,sha256}]}`. Sort file records ordinally. Write the manifest last with UTF-8 no BOM. Never manifest arbitrary raw publish contents.
- [ ] In each publisher evaluate `dotnet msbuild src/Scrinia/Scrinia.csproj -getProperty:Version`, strip command whitespace, validate one version value, retain the existing project/profile selection and publish to separate raw/staged directories. Invoke the shared utility once after optional plugin publish. Remove duplicate native allowlists from scripts. Update manifest comments to describe version/RID output. Plain publishing does not emit plugin subtree or manifest. Avoid executing both publishers concurrently against the same `bin/obj` outputs.
- [ ] Run Windows plain and embeddings publishing to fresh output roots, then the artifact tests and package exclusion tests. Native Linux/macOS execution belongs to Task 14; do not mark it passed locally. Contributor gates, then commit `build: stage versioned embeddings bundles from shared payload policy`.

### Task 10: Validate bundle identities and bounded sources

**Files:** Create `src/Scrinia/Commands/EmbeddingsBundlePolicy.cs`, `EmbeddingsBundleManifest.cs`, `tests/Scrinia.Tests/EmbeddingsBundleManifestTests.cs`, `tests/Scrinia.Tests/EmbeddingsBundleTestFixture.cs`; modify `src/Scrinia/Scrinia.csproj`, `Commands/CliJsonContext.cs`.

**Interfaces:** All new runtime types internal. DTOs and validator:

```csharp
internal sealed record EmbeddingsBundleFile(string Name, long Length, string Sha256);
internal sealed record EmbeddingsBundleManifest(int Version, string Plugin,
    string PluginVersion, string Rid, EmbeddingsBundleFile[] Files);
internal sealed record ValidatedEmbeddingsBundle(string Root, string PayloadDirectory,
    EmbeddingsBundleManifest Manifest);
internal enum EmbeddingsInstallStatus
{
    Success, InvalidBundle, IncompatibleIdentity, SelectionConflict,
    ExistingContentConflict, InstallationFailed, InstalledConfigurationFailed,
    InstalledModelPreparationFailed
}
internal sealed record EmbeddingsInstallResult(EmbeddingsInstallStatus Status,
    string? Destination, string Message, bool AlreadyInstalled = false);
```

`EmbeddingsBundlePolicy.GetFileNames(string rid) -> IReadOnlyList<string>` includes the executable. `EmbeddingsBundleValidator.Validate(string root, string hostVersion, string rid) -> ValidatedEmbeddingsBundle` throws internal `EmbeddingsBundleException` with `Status` (InvalidBundle or IncompatibleIdentity). The installer converts these to typed results. `ValidatedEmbeddingsBundle` is an observation, not proof that later filesystem reads are unchanged. Test fixture `EmbeddingsBundleTestFixture.Create(string version, string rid) -> EmbeddingsBundleTestFixture` owns temp Root/Home/Workspace, emits all approved files with deterministic bytes and real hashes, and implements IDisposable with contained cleanup.

- [ ] Add this validation test and theories for every manifest field, supported platform and bound. The fixture constructs manifest bytes through `CliJsonContext.Default.EmbeddingsBundleManifest`, not hand-built valid JSON.

```csharp
[Fact]
public void TamperedPayloadIsRejectedWithoutCreatingHome()
{
    using var fixture = EmbeddingsBundleTestFixture.Create("0.6.0", "win-x64");
    string executable = Path.Combine(fixture.Root, "plugins", "scri-plugin-embeddings", "0.6.0", "win-x64", "scri-plugin-embeddings.exe");
    File.AppendAllText(executable, "tampered");
    EmbeddingsBundleException error = Assert.Throws<EmbeddingsBundleException>(() =>
        EmbeddingsBundleValidator.Validate(fixture.Root, "0.6.0+source-sha", "win-x64"));
    Assert.Equal(EmbeddingsInstallStatus.InvalidBundle, error.Status);
    Assert.False(Directory.Exists(fixture.Home));
}
```

- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter FullyQualifiedName~EmbeddingsBundleManifestTests`; record initial red.
- [ ] Embed `release/embeddings-payloads.json` into the host as `Scrinia.EmbeddingsPayloadPolicy.json`. Read only this resource for runtime allowed names; never trust an adjacent policy file. Add manifest DTOs to CliJsonContext. Bounded streaming JSON input rejects duplicate/unknown/missing properties, unknown version, wrong plugin, malformed SHA, negative/overflow lengths and inconsistent count/total before opening payloads. Compare host version after removing `+` informational metadata; reject prerelease/different version when host is stable 0.6.0.
- [ ] Require source root directory and exact derived payload subtree. Record names are leaf names only, ordinal unique, with case-fold collision refusal for portability. Reject separators, rooted names, `.`/`..`, ADS colon, and actual link targets outside the source. Validate each parent component and source file identity, length and streamed SHA; extra runtime files or missing policy members fail. Root host/manifest are not runtime member records. Do not treat source hash checking as a signature/authenticity guarantee.
- [ ] Cover explicit path pointing to archive/URL/nonexistent directory; version/RID mismatch; bounds exactly at and above limits (length declarations and bounded stream, no 1 GiB allocation); duplicate names with case changes; bad/missing executable; unknown extra file; valid all-three-RID fixture; source symlink escape; denied inspection (fault seam where OS permissions cannot reproduce); malformed UTF-8 and duplicated JSON fields. Assert no home/config creation.
- [ ] Run manifest tests, package exclusion tests and contributor gates. Commit `feat: validate bounded embeddings release manifests`.

### Task 11: Install immutable payloads under a home lock

**Files:** Create `src/Scrinia/Commands/EmbeddingsBundleInstaller.cs`, `tests/Scrinia.Tests/EmbeddingsBundleInstallerTests.cs`; modify `src/Scrinia.Core/DurableFile.cs` only for narrowly reusable parent-directory synchronization and existing internals access if needed. Extend `tests/Scrinia.TestProcess/AdmissionCommands.cs` for concurrent process installation, without exposing a new user CLI command.

**Interfaces:** `EmbeddingsBundleInstaller.Install(string sourceRoot, string homeRoot, string hostVersion, string rid, CancellationToken ct = default) -> EmbeddingsInstallResult`. It validates before mutation; no model/config operations. Existing `FileLock.AcquireExclusive` protects `<home>/plugins/.scri-plugin-embeddings.install.lock`. New internal `DurableFile.SyncParentDirectory(string path) -> void` calls existing native synchronization implementation for `Path.GetDirectoryName(path)`. Test seam is AsyncLocal `Func<EmbeddingsInstallPhase,string,Exception?>? FailureInjector`; phases `BeforeCopy`, `AfterCopy`, `BeforeRename`, `AfterRename`, `BeforeDirectorySync`. Check `ct` throughout streaming; reset seam in finally.

- [ ] Add install/idempotence tests using Task 10's fixture and an isolated home. Use actual temp files and destination enumeration; do not mock successful filesystem outcomes.

```csharp
[Fact]
public void RepeatInstallPreservesMutableStateAndSource()
{
    using var fixture = EmbeddingsBundleTestFixture.Create("0.6.0", "win-x64");
    string before = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        File.ReadAllBytes(Path.Combine(fixture.Root, "embeddings-bundle.json"))));
    EmbeddingsInstallResult first = EmbeddingsBundleInstaller.Install(fixture.Root, fixture.Home, "0.6.0", "win-x64");
    Assert.Equal(EmbeddingsInstallStatus.Success, first.Status);
    string state = Path.Combine(first.Destination!, "state");
    Directory.CreateDirectory(state);
    File.WriteAllText(Path.Combine(state, "user-state"), "keep");
    EmbeddingsInstallResult second = EmbeddingsBundleInstaller.Install(fixture.Root, fixture.Home, "0.6.0", "win-x64");
    Assert.True(second.AlreadyInstalled);
    Assert.Equal("keep", File.ReadAllText(Path.Combine(state, "user-state")));
    Assert.Equal(before, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        File.ReadAllBytes(Path.Combine(fixture.Root, "embeddings-bundle.json")))));
}
```

- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter FullyQualifiedName~EmbeddingsBundleInstallerTests`; expected initial red: missing installation behavior.
- [ ] Validate Task 10's manifest/source first. After acquiring installation lock, revalidate destination/source identity. Destination is `<home>/plugins/scri-plugin-embeddings/<version>/<rid>`; unique staging sibling is `.<rid>.staging-<guid>`, which discovery never matches. Existing directory passes only if immutable runtime files exactly equal manifest and any mutable data is confined to the allowed `state/` subtree. Reject unexpected runtime files, links, missing files and different bytes; do not merge/overwrite. Preserve unrelated versions.
- [ ] Open source files with stable read handles where supported, stream each to `FileMode.CreateNew` staging files, calculate SHA/count while copying, flush with `Flush(flushToDisk: true)`, preserve Unix mode and verify staged inventory. If source changes/replaces during copy, staged hashes/length must still match the captured validated manifest or fail. Revalidate containment before every open/rename; do not use recursive copy.

```csharp
using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
using var target = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
source.CopyTo(target);
target.Flush(flushToDisk: true);
// In production use the bounded hashing copy loop, checking ct and declared size.
// Then verify inventory and hashes before publication.
Directory.Move(stagingDirectory, destinationDirectory);
DurableFile.SyncParentDirectory(destinationDirectory);
```

- [ ] Synchronize newly created parent directories as well as the final rename. On post-rename sync failure, never delete final files: verify full destination and retry synchronization; report success only after durability is established, otherwise InstallationFailed with retained-path retry guidance. On earlier failure, remove only this attempt's verified staging directory while holding the lock. Unknown old staging directories remain untouched unless their ownership is positively established by a separate recorded attempt marker. Cancellation cannot turn a potentially committed installation into cleanup of the destination.
- [ ] Add fault cases for copy/hash/source replacement, permission preservation, cancellation, rename, post-rename sync and cleanup; same identity different content; extra runtime file; untouched other version; `state/` preserved; source unchanged inventory; two simultaneous processes converge to one complete payload. For uncertain rename, assert retained complete destination and failure diagnostic, then successful idempotent retry. Use native subprocess tests for lock serialization and native Unix mode tests; report unavailable platforms as unknown.
- [ ] Run installer/manifest tests, existing durability tests and contributor gates. Commit `feat: install embeddings bundles atomically under SCRINIA_HOME`.

### Task 12: Connect setup, activation and legacy compatibility

**Files:** Modify `src/Scrinia/Commands/ScriniaCommands.Setup.cs`, `WorkspaceSetup.cs` only if needed to expose existing effective selection provenance internally; retain `EmbeddingsHost.cs` home-only resolver; create `tests/Scrinia.Tests/SetupEmbeddingsBundleTests.cs`; extend `ModelRelocationTests.cs`, `SetupMergeRetirementTests.cs`, `CliHelpTextTests.cs`.

**Interfaces:** Add optional `string? embeddingsSource = null` immediately before `CancellationToken cancellationToken = default` to `ScriniaCommands.Setup`. Existing named callers remain compatible; update any positional cancellation callers explicitly. Add internal `ResolveEmbeddingsSource(string? explicitSource, string executableDirectory) -> string?` and `ValidateEmbeddingsSelection(string pluginVersion) -> EmbeddingsInstallResult?` (null means no conflict), both on a small internal setup helper in the installer file or a focused new `EmbeddingsBundleSetup.cs`. No public plugin API. Model preparation continues existing flow; typed stage failure extends Task 10 result statuses.

- [ ] Add source-resolution tests independent of network. Fixture creates a sibling manifest and explicit alternate source; explicit wins even when invalid. Assert hooks/uninstall-hooks + explicit source returns nonzero before installation. Add CLI help assertion for `--embeddings-source` with a directory description.

```csharp
[Fact]
public void ExplicitSourceWinsOverSiblingDiscovery()
{
    using var fixture = EmbeddingsBundleTestFixture.Create("0.6.0", "win-x64");
    string explicitPath = Path.Combine(fixture.Root, "missing-explicit");
    Assert.Equal(Path.GetFullPath(explicitPath),
        EmbeddingsBundleSetup.ResolveEmbeddingsSource(explicitPath, fixture.Root));
    // The subsequent validator must reject it; it cannot fall back to fixture.Root.
}
```

- [ ] Run `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj -c Release --filter "FullyQualifiedName~SetupEmbeddingsBundleTests|FullyQualifiedName~CliHelpTextTests"`; record initial red.
- [ ] Validate option combinations and explicit source before `WorkspaceSetup.Configure` or hook/model mutation. With no explicit source, look for sibling manifest using positive filesystem inspection; no manifest means existing normal setup flow. Resolve host informational version and RuntimeInformation.RuntimeIdentifier, inspect effective environment/custom-plugin selection before installation, and return SelectionConflict for incompatible higher-priority settings. Preserve all environment variables.
- [ ] Invoke Task 11 before any path can report setup complete (including Ollama early return). After installation, persist `plugins:embeddings=scri-plugin-embeddings` and `plugins:embeddings:version=<version>` together through the existing Core workspace-config authority under its repaired admission. Use one existing `WorkspaceConfig.Save`/mutation authority rather than two independent writes. Re-read effective selection and resolve installed executable before claiming activation. On configuration refusal return InstalledConfigurationFailed with destination and retry command; retain installed payload and old config. On model failure return InstalledModelPreparationFailed; never print full completion. Preserve existing provider-selection/Ollama decisions where compatible.
- [ ] Separate genuine legacy migration from bundle install: when a new manifest/versioned subtree exists, exclude that subtree from `MigratePluginsTree`; continue eligible unrelated legacy model/tree migration. A previous migration marker neither suppresses new install nor gets created by it. Do not move new bundle files or treat version directories as plugin files. Keep existing migration compatibility tests, adding old marker + new bundle, no configured version, flat legacy tree and new tree together, and setup retry after selection failure.
- [ ] Add stage-level tests with existing fake model downloads: extracted-host auto-discovery, NuGet-host explicit source, no source normal flow, hooks conflict, selection environment conflict without mutation, tracking journal blocking config after install, model failure preserving payload, successful retry, immutable source/package tree, and serve never installing adjacent bundles. Diagnostics go to stderr, failures nonzero, success describes version/RID/path/activation/model stage without implying GPU inference ran.
- [ ] Run setup/model-relocation/plugin-discovery/help tests and contributor gates. Apply repository UX polish review to new copy and address findings. Commit `feat: install bundled embeddings through scri setup`.
