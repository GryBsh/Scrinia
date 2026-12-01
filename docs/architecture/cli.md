# CLI Architecture

The Scrinia CLI (`scri`) is a .NET 10 executable that serves as both a command-line tool and an MCP server. Self-contained release archives use a trimmed host. On Linux and macOS, the archive's build-matched `libSystem.Native.so` or `libSystem.Native.dylib` must remain beside `scri`; filesystem classification depends on this companion in both plain and embeddings archives. The managed NuGet tool uses the installed .NET runtime and has no archive companion asset.

## Project Layout

```
src/Scrinia/
  Scrinia.csproj            net10.0 exe, AssemblyName: scri
  Program.cs                Entry point (ConsoleAppFramework host)
  Commands/
    ScriniaCommands.cs      Partial CLI command class (split across ScriniaCommands.*.cs)
    BundleCommands.cs        Public bundle command group; delegates to ScriniaCommands
    WorkspaceSetup.cs       Root resolution and legacy ambient store adapter
    EmbeddingsHost.cs       Plugin discovery and legacy embedding adapters
    OrphanStoreReporter.cs  Orphan-store migration warnings
    MaintenanceSchedulerHost.cs  Bounded background maintenance lifecycle
    WorkspaceConfig.cs      .scrinia/config.json management
    ConfigJsonContext.cs     Source-gen JSON for config
  Services/
    WorkspaceRuntimeFactory.cs  Root-bound store and service construction
    WorkspaceRuntime.cs     Operation admission and ordered shutdown
    EmbeddingSession.cs     Per-runtime providers, contributors and sinks
    McpPluginHost.cs        MCP client for child-process plugins
    PluginClientJsonContext.cs  Source-gen JSON for plugin comms
```

## ConsoleAppFramework v5

The CLI uses ConsoleAppFramework v5, a source-generated CLI framework with zero reflection. This is critical for trimming compatibility.

```csharp
// Program.cs
var app = ConsoleApp.Create();
app.Add<ScriniaCommands>();
app.Add<BundleCommands>("bundle");
app.Run(args);
```

`app.Add<T>()` registers each public method on the type as a top-level command. `app.Add<T>("prefix")` nests commands under that prefix — `ScriniaCommands.Store` becomes `scri store`, while `BundleCommands.Export` becomes `scri bundle export`. The `ScriniaCommands` partials keep command implementations organized by area; helper methods that should not be commands are `internal` or `private`, so the source generator skips them. `BundleCommands` provides the public `bundle` command group and forwards its operations to the internal implementations on `ScriniaCommands`.

### Pitfalls

- `[Argument]` attribute requires `using ConsoleAppFramework;`
- XML doc comment aliases must not duplicate auto-generated option names
- Source generation happens at compile time; adding new commands requires rebuilding

## Workspace Discovery

`WorkspaceRoot.Resolve` chooses the workspace for a command. An explicit root takes precedence. With no explicit root, discovery follows these steps.

1. Walk up from `cwd` looking for the nearest enclosing git repository (a `.git` entry,
   which may be a directory or, in worktrees and submodules, a file)
2. If found, that repository's root is the workspace root
3. If no enclosing repository is found, `cwd` is the workspace root and no upward search
   happens
4. `.scrinia/memories/` and any topic subdirectories beneath it are created lazily by the first
   write, not during workspace-root resolution

## Workspace lifetime

Commands that use local memory open one `WorkspaceRuntime`. Its factory captures the root, builds
the store with its ranker and background work group, initializes requested embeddings, and publishes
a fixed `WorkspaceServices` instance. Direct CLI searches receive that workspace’s candidate limit
and contributors. Ordinary commands hold one foreground operation lease around store access and
awaited observers. A command releases its lease before closing the runtime, including on exceptions.

Setup, tracking, shared-base configuration and other administrative operations can resolve the root
without opening a store. Setup prepares configuration and models before opening any required
embedding pipeline. Consolidation lists candidates on its own store during construction and enables
embeddings only when a live run has eligible work.

On shutdown the runtime closes foreground admission and waits for active operations, stops maintenance,
then drains its own background operations and flushes fact caches before disposing owned resources.
The command waits up to ten seconds for normal completion and two further seconds for cancellation.
If that observation expires, it warns on stderr. The runtime retains its resources until actual cleanup
finishes, including plugin calls still using them.

## MCP Server Mode

When `scri serve` is invoked, the CLI starts an MCP server over stdio transport:

```csharp
builder.Services
    .AddMcpServer(options => options.ServerInstructions = ScriniaPrimer.McpInstructions)
    .WithStdioServerTransport()
    .WithTools(new ScriniaMcpTools(services), ScriniaMcpTools.CreateToolSerializerOptions())
    .WithPrompts<ScriniaMcpPrompts>()
    .WithResources(new WorkspaceMemoryResources(services));
```

The MCP server uses stdio transport and exposes tools, prompts, and resources. The tools are
provided by `ScriniaMcpTools`, a sealed partial class registered with source-generated serializer
options for trimmed publishing. The registered tools and memory resource borrow the session’s
services and acquire a lease for each invocation. The host stops its transport before the owning
command closes the runtime. Configuration reload watchers are disabled. Server instructions come
from `ScriniaPrimer.McpInstructions`.

Each operation is its own tool with its own schema: `guide`, `remember`, `recall`, `search`, `list`, `forget`, `compact`, `link`, `restore`, and `facts`. Skill-path routing (`/skill/...`) handles skill create/load inside `remember`/`recall`.

## Shared Server Mode

`scri shared serve` hosts the isolated shared-memory MCP server over the same stdio transport. It
registers exactly the ten `shared_*` tools through `WithTools<SharedTools>` and fails before the
transport starts when no base is enabled (`NO_SHARED_BASES_ENABLED`). The executable owns only the
host adapter; every shared abstraction lives in Core and is consumed through Core interfaces.

```csharp
// Scrinia/Commands/ScriniaCommands.SharedServe.cs
var adapter = new SharedServeHostAdapter(homeConfigStore, workspaceConfig, registry, runtimeFactory);
adapter.OpenEnabledBases();          // fails before transport when no base is enabled
_ = new SharedServer(...).GetEnabledBaseSummaries();   // shared orchestration, Core interfaces only
builder.Services.AddMcpServer().WithStdioServerTransport().WithTools<SharedTools>();
```

`SharedServeHostAdapter` is the executable composition root: it resolves the Core services, fails
before transport when the `Scrinia:Shared:Enabled` key is absent or parses to zero bases, and opens
every enabled base that Core can validate. An unavailable base (deleted or otherwise invalid root) is
skipped rather than failing startup, so a single bad base never takes down the server.

Local `scri serve` and shared `scri shared serve` are disjoint: the local surface still registers
`WithTools<ScriniaMcpTools>` and the shared surface registers `WithTools<SharedTools>`; the two tool
name sets are disjoint.

## Embeddings Integration

Explicit `setup` accepts an adjacent embeddings manifest or `--embeddings-source`, verifies its
exact version/RID/payload, copies into
`SCRINIA_HOME/plugins/scri-plugin-embeddings/0.6.0/<rid>/`, and selects name/version in workspace
configuration through one locked fresh-read mutation. Source files remain unchanged. Later
configuration/model failures retain the verified installation and provide a source/workspace retry.
Success confirms installation, configuration, and path selection, not initialization or inference.
`serve` never installs a release bundle; legacy executable-relative migration is separate.

Setup and discovery share runtime identity: `win-x64`, `linux-x64`, and `osx-arm64`; exactly
`ubuntu.24.04-x64` additionally resolves to `linux-x64` only with actual Linux/X64 process and
positive GNU-libc evidence. Windows/Linux use Vulkan, macOS CPU/Metal. Model2Vec/GGUF first-run
downloads write below `SCRINIA_HOME/models` and require network access.

### Provider Selection

`EmbeddingSession` selects the embeddings path in this order:

An explicitly configured HTTP provider (`ollama`, `openai`, `voyageai`, `azure`, or `google`)
takes precedence over both the Vulkan plugin and built-in Model2Vec. In that case, the plugin and
Model2Vec initialization paths are skipped.

**Built-in embeddings (in-process fallback):**
- Create `EmbeddingOptions` from workspace config
- Create the provider with `EmbeddingProviderFactory.CreateUnregistered`
- Create `VectorStore(embeddingsDir)` + `HybridReranker(provider, store, weight)`
- Create `CoreEmbeddingEventHandler(provider, store, logger)` (in-process event sink)
- Publish the contributors and sink in the runtime’s fixed services

**Optional Vulkan plugin (child process, preferred when installed):**
- Resolve the configured plugin name from `plugins:embeddings` (default:
  `scri-plugin-embeddings`), then its executable through the mandatory
  `SCRINIA_HOME/plugins/<plugin>/<version>/<rid>/` hierarchy — there is no flat plugin fallback.
- If found: launch via `McpPluginHost`; the plugin takes ownership of the embedding path
  and built-in Model2Vec is skipped
- If no plugin is found: initialize the in-process provider, normally Model2Vec
- If the installed plugin fails to start or becomes unavailable: do not initialize Model2Vec;
  search remains available through BM25 and path scoring, but semantic plugin scoring is absent

This means semantic search works out of the box with zero plugins installed when the built-in
Model2Vec model files are available at `SCRINIA_HOME/models/m2v-MiniLM-L6-v2/`. An installed plugin is
an explicit preference; if plugin startup fails, Scrinia does not silently fall back to Model2Vec.

### CoreEmbeddingEventHandler

In-process `IMemoryEventSink` that handles embed-and-index:

- **On store:** Embeds full content + per-chunk vectors, upserts to VectorStore
- **On append:** Embeds the new chunk, upserts to VectorStore
- **On forget:** Removes all vectors for the memory from VectorStore

## Plugin Host (Optional Vulkan)

### Architecture

The optional Vulkan GPU plugin runs as a separate executable communicating via MCP over stdio:

```
scri (MCP client) <--stdio--> scri-plugin-embeddings (MCP server)
```

This architecture is necessary because the trimmed single-file CLI host is incompatible with dynamic assembly loading (CoreLib type forwarder conflicts).

### McpPluginHost

`McpPluginHost` manages the plugin lifecycle:

```csharp
internal sealed class McpPluginHost : ISearchScoreContributor, IMemoryEventSink, IAsyncDisposable
```

It implements both extension interfaces so the CLI can use a single object for all plugin interactions.

### Startup Sequence

1. `EmbeddingSession` resolves the configured plugin name from
   `plugins:embeddings` (default: `scri-plugin-embeddings`) and its executable through the mandatory
   `SCRINIA_HOME/plugins/<plugin>/<version>/<rid>/` hierarchy — never the executable-relative
   plugins tree and never a flat fallback.
2. For each discovered plugin executable:
   - Launch as child process via `StdioClientTransport`
   - Pass `--data-dir`, `--models-dir`, and `--config KEY=VALUE` arguments
   - Call `ListToolsAsync()` to detect capabilities
3. Wire up plugin based on detected tools:
   - `search` tool present: register as `ISearchScoreContributor`
   - `upsert`/`remove` tools present: register as `IMemoryEventSink`
   - `status` tool present: health check capability

### Capability Detection

The plugin host discovers capabilities dynamically:

```csharp
var tools = await _client.ListToolsAsync(ct);
_hasSearch = tools.Any(t => t.Name == "search");
_hasUpsert = tools.Any(t => t.Name == "upsert");
_hasRemove = tools.Any(t => t.Name == "remove");
_hasStatus = tools.Any(t => t.Name == "status");
```

### Fault Tolerance

- Auto-reconnect up to 3 times on plugin crash
- After 3 failures, set `_degraded = true` and fall back to BM25-only search
- All plugin calls wrapped in try/catch returning null/no-op on failure
- Plugin failure never breaks core memory operations

### Config Passthrough

Nonsecret workspace configuration is forwarded to plugins as CLI arguments. Secret keys are passed in the child environment.

```
scri-plugin-embeddings --data-dir /path/.scrinia --models-dir "$SCRINIA_HOME/models" --config Scrinia:Embeddings:Provider=vulkan
```

## Configuration Resolution

`WorkspaceConfig` manages `.scrinia/config.json`:

```csharp
public static string? Get(string key, string workspaceRoot)
{
    // 1. Environment variable (KEY with : → _, uppercased)
    // 2. Config file value
    // 3. null (caller uses default)
}
```

The config file is a flat `Dictionary<string, string>` with case-insensitive keys.

## Compatibility contexts

The parameterless MCP tool constructor, the legacy static memory resource and ambient store,
search and sink adapters support existing embedders and fixtures. They resolve async-local values
and process defaults. Local CLI and stdio sessions receive explicit services throughout, including
their private session budgets and ephemeral stores.

## Output Rendering

The CLI uses Spectre.Console for rich terminal output:
- Tables with colors for `list` and `search` results (bypassed when `--json` is used)
- Progress bars for `setup` (model download)
- Formatted memory content for `show`
- Markup for status messages

## Build and Publish

```powershell
# Development build
dotnet build src/Scrinia/Scrinia.csproj

# Trimmed single-file release
dotnet publish src/Scrinia/Scrinia.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:PublishTrimmed=true
```

### Trimming Safety

The CLI is safe for trimming because:
- All JSON serialization uses source-gen contexts (`BundleJsonContext`, `FileStoreJsonContext`, `ConfigJsonContext`, `PluginClientJsonContext`, `CliJsonContext`, `ScriniaMcpJsonContext`)
- ConsoleAppFramework v5 is source-generated (no reflection)
- No dynamic assembly loading (plugins are child processes)
- `InternalsVisibleTo` for test access only

## JSON CLI Output

All CLI commands support a `--json` flag for machine-readable JSON output. A source-generated `CliJsonContext` ensures trimming safety. When `--json` is passed, Spectre.Console rendering is bypassed and structured JSON is written to stdout instead.

## Test Coverage

`Scrinia.Tests` covers:
- The MCP tools (`guide`, the per-verb memory tools, and `facts`)
- Store operations and edge cases
- Search ranking and scoring
- Encoding and chunking
- Bundle export/import
- Workspace discovery
- Configuration resolution
- Embeddings (VectorStore, VectorIndex, MemoryVectorIndexer, HybridReranker, BertTokenizer, SafeTensorsReader, Model2Vec, API providers)

Test isolation uses `TestHelpers.StoreScope` which redirects workspace, store directory, ephemeral store, and `SessionBudget` via `AsyncLocal` overrides.
