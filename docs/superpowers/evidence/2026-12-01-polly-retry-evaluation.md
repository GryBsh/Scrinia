# Retry-only Polly evaluation

December 1, 2026 · **KEEP the T1 retry policy.**

T1 is Scrinia's retry implementation with a configurable clock. The isolated Polly.Core 8.9.1 candidate changed the number of calls that a public `RetryPolicy.ExecuteAsync<T>` caller can observe. A result classifier that accepts the first result under T1 can instead exhaust its retry budget. Independent review also found that preserving the existing retry contract leaves the adapter responsible for almost all policy decisions. Both findings fail the adoption gate.

| Revision | Commit |
| --- | --- |
| T1 retry policy | `1438a4d8e4297c81d7e4b8a7e7304dbb160d4e15` |
| Isolated production candidate | `a945aa2d6f09b53a3925e6d1d9d0a97a15bf4a44` |

## Behavioral checks

A test-only prototype used the same fake-clock scripts as T1. A single-attempt stub failed 25 of 31 cases. The implemented Polly prototype passed all 31, then all 35 when the comparison included captured scheduling, ownership on exhaustion and the oversized timer case. The production candidate removed the prototype and test-only package reference. Its 36 focused cases passed, including a check that immediate success leaves the caller's clock untouched.

The scripts covered 503 and 429 followed by success, distinct HTTP requests, immediate success and permanent 400, IO and timeout exceptions, permanent and terminal exceptions, generic and synchronous results, retry limits and jitter, the five-minute computed-delay ceiling, longer and shorter server guidance, both HTTP header forms, exact disposal and logger failure ordering, and cancellation before entry and during delay. They checked exception identity, token identity, warning severity, structured field types, retry numbering and callback scheduling.

### Callback context discriminator

The scheduler test exercises continuation placement. Independent review identified a separate question about ambient state flowing between a callback and the caller-supplied classifier. In a fresh process for each revision, one unchanged .NET 10 console probe invoked the public five-argument asynchronous overload with these delegates, `MaxRetries = 2`, `BaseDelayMs = 1`, a null logger, and a five-second completion bound.

```csharp
var ambient = new AsyncLocal<int>();
var observations = new List<int>();
int calls = 0;
Func<Task<int>> operation = () =>
{
    ambient.Value = 1;
    return Task.FromResult(++calls);
};
Func<int, bool> classifier = _ =>
{
    observations.Add(ambient.Value);
    return ambient.Value == 0;
};
```

| Packaged Core assembly | Operation calls | Classifier observations | Returned result | DLL SHA-256 |
| --- | ---: | --- | ---: | --- |
| T1 | 1 | `[1]` | 1 | `acb196b7441854fa525eca3a1afb7fbd718bd905d1c79827c4e76b5d62733b0e` |
| Candidate | 3 | `[0, 0, 0]` | 3 | `e9af3c4240aaca29c5ade2057feb1adbc232084aec6f3cc9a679f28d0d241d59` |

Both package assemblies reported informational version `0.6.0+` followed by the corresponding full Git SHA above. A separate run against the candidate's Debug `Scrinia.Core.dll` from the test output directory produced the same three-call outcome.

The candidate wraps the operation in a separate asynchronous lambda to produce Polly's internal result payload. Its synchronous modification of the execution context disappears on return from that boundary. A caller can therefore repeat work that succeeded on the first attempt under T1.

## Dependency and maintenance comparison

The comparison used the restored NuGet manifest, its included net10.0 assembly and `dotnet list <project> package --include-transitive` for Core and the CLI at each revision. Polly.Core 8.9.1 is BSD-3-Clause, the same license as Scrinia. Its net10.0 group has zero package dependencies. All pre-existing package versions resolved identically on both revisions. [Polly.Core package metadata](https://packages.nuget.org/packages/Polly.Core/8.9.1#dependencies-body-tab) · [Tagged retry implementation](https://github.com/App-vNext/Polly/blob/8.9.1/src/Polly.Core/Retry/RetryResilienceStrategy.cs)

| Project | T1 top-level / transitive | Candidate top-level / transitive | Delta |
| --- | --- | --- | --- |
| Scrinia.Core | 3 / 1 | 4 / 1 | Adds Polly.Core directly |
| Scrinia CLI | 4 / 32 | 4 / 33 | Adds Polly.Core through Core |

Top-level totals include auto-referenced ILLink Tasks 10.0.7. Ordinary solution restore also regenerated `benchmarks/Scrinia.LongMemEvalV2.Worker/packages.lock.json`, adding the Polly.Core transitive entry and the Scrinia.Core project dependency edge. The generated delta was retained externally and only that file was restored to its committed contents for clean native validation. A locked-dependency adoption would also need this update.

The candidate retains all public retry overloads and removes both retry loops. Polly owns attempt iteration. Scrinia still owns classification, zero-budget and terminal-predicate behavior, jitter and cap, HTTP header selection, structured warnings, disposal and cancellation-aware waiting. The adapter adds per-invocation pipeline construction, a wrapped result and asynchronous context rental. Its retry source diff adds 59 lines and removes 50. Independent review found no material maintenance reduction. Performance was not measured.

## Solution and native gates

| Check | Outcome |
| --- | --- |
| Candidate default solution suite | `rtk dotnet test Scrinia.sln` passed 6,256 tests across five projects in 1,258.1 seconds. RTK reported zero warnings and omitted the skipped count. |
| Candidate Release build | `rtk dotnet build Scrinia.sln -c Release` built 20 projects with zero warnings and errors in 10.82 seconds. |
| Windows x64, T1 and candidate | Each passed 12 top-level stages and 32 lifecycle stages, including trimmed ReadyToRun publishes, package install/update/uninstall, extracted version, public setup, native DLL loading and stdio checks. |
| Linux x64 | No authorized native lane was available for either revision. |
| macOS Arm64 | No authorized native lane was available for either revision. |
| Public behavioral parity | Failed on the independently reproduced callback-context case. |
| Material maintenance reduction | Independent review found the candidate retained policy glue and added adapter responsibilities. |

Windows lifecycle and the normal solution suite both passed. The reproduced public API difference and maintenance finding establish KEEP independently of the missing platform evidence.

| Windows artifact | T1 bytes | Candidate bytes | Delta bytes |
| --- | ---: | ---: | ---: |
| Stable NuGet package | 3,969,618 | 4,072,244 | +102,626 |
| Plain ZIP | 21,926,197 | 22,109,582 | +183,385 |
| Embeddings ZIP | 63,993,441 | 64,279,194 | +285,753 |
| Plain uncompressed tree | 52,329,051 | 52,718,748 | +389,697 |
| Embeddings uncompressed tree | 160,021,345 | 160,640,483 | +619,138 |

The first three lengths and the SHA-256 values below come from `lane-artifacts.json`. Uncompressed totals sum the member lengths in `evidence/{plain,embeddings}-members.txt`. The candidate's `scri.exe` grew by 389,697 bytes in both trees and the packaged plugin executable grew by 229,441 bytes. All six native DLL hashes and sizes matched. Compressed archive differences also include packaging metadata.

| Artifact SHA-256 | T1 | Candidate |
| --- | --- | --- |
| Stable NuGet package | `2ade2b10469e0e0c1b4fc6ef382b3d2de363ae0a531db07c1f90455912ced354` | `89e1fdd08c35d81d6af68e50fcd6358effa7f68228b3294b03b848f4ce630e0e` |
| Plain ZIP | `0ea751cefb414b8a4a42802e5f1635694502e1122e6cc8fce2336e36cf3e3837` | `7257258b4a0fe75cebb2530e650db19df94944486ff1ce533ea81d0bbb7fca6a` |
| Embeddings ZIP | `421e4ae2c89837c2b8483c80f6c9241c6e32ad3b8de01cb3713111ad5c14fc39` | `857da8323a8cf8ecb8ed8148ed4d94ca31d0a98537a1e54a064f7b565d66b9f1` |

## Reproduction evidence

The maintained Windows validator ran against each clean exact revision with SDK 10.0.203, native x64 PowerShell and fresh external output roots. The process environment supplied the missing `PROCESSOR_ARCHITECTURE=AMD64` after verifying native X64, and disabled SDK first-run PATH and certificate changes, telemetry and workload-update notifications. The first two T1 attempts retained evidence of the missing architecture variable and a first-use PATH registry write, respectively. The completed comparable run uses the corrected environment. The validator packs, publishes trimmed ReadyToRun hosts, extracts archives and exercises local installation and public setup. Its checks provide no Native AOT compilation result. [Release orchestrator](../../../scripts/release/Validate-Release.ps1) · [Publish configuration](../../../publish.ps1)

Local evidence is retained under `C:/Users/nickd/.codex/artifacts/scrinia-polly-evaluation-20261201/`. The comparable runs are `baseline-win-x64-1438a4d8-isolatedenv` and `candidate-win-x64-a945aa2d`. Each contains its manifest, stage outcomes and logs, member manifests, completion markers and measured artifacts. The `asynclocal-discriminator-a945aa2d` directory retains source, project, extracted package assemblies, per-run outputs and the generated worker lockfile diff.

To repeat the callback comparison, build the retained `Probe.csproj` in Release, extract `tools/net10.0/any` from the two measured packages into `baseline` and `candidate`, respectively, then run these commands from the probe directory. Each invocation gets a fresh process.

```powershell
rtk proxy dotnet build Probe.csproj -c Release
rtk proxy dotnet bin/Release/net10.0/Probe.dll baseline/tools/net10.0/any
rtk proxy dotnet bin/Release/net10.0/Probe.dll candidate/tools/net10.0/any
```
