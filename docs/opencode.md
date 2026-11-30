# OpenCode integration

Scrinia provides MCP memory tools and an optional OpenCode plugin that adds saved context and
memory guidance to model requests. Configure both in the project where you want to use memory.

## Install the project integration

Make sure `scri` and `opencode` are on PATH, then run:

```sh
scri setup --hooks --workspace-root /path/to/your/project
```

Accept the OpenCode plugin and agent-guidance prompts. Hook setup skips the embedding model
download flow. It installs these OpenCode-facing artifacts in the workspace:

| Artifact | Purpose |
|---|---|
| `AGENTS.md` managed block | Instructions for using Scrinia memory |
| `.opencode/skills/scrinia-memory/SKILL.md` | Reusable memory workflow |
| `.opencode/plugin/scrinia.ts` | Automatic context and hint integration |

These files are workspace-scoped even without `--project`; that flag controls the separate
hook configuration locations for other clients. Setup does not register an MCP server in
OpenCode's configuration.

Setup probes `opencode --version` and selects the V1 or V2 plugin template. An unsupported,
unreadable, or timed-out version leaves an existing plugin untouched. The installer replaces
only a file carrying Scrinia's managed marker; it preserves an unmarked, user-authored plugin.
Edits inside a managed plugin are replaced when setup runs again.

Rerun setup after upgrading OpenCode or moving the Scrinia executable, then reload the project
in OpenCode. V1 plugin implementations cannot run in V2; Scrinia retains its separate V1
template for V1 installations. OpenCode V2 discovers both `.opencode/plugin/` and
`.opencode/plugins/`, so Scrinia keeps the existing path when upgrading. See OpenCode's
[plugin migration guide](https://opencode.ai/docs/build/plugins/migrate-v1).

## Connect the MCP tools

Merge this example into your project's `opencode.jsonc`, replacing both absolute paths. This
example uses Windows paths; use the installed `scri` path and project path on Linux or macOS.

```json
{
  "mcp": {
    "servers": {
      "scrinia": {
        "type": "local",
        "command": [
          "C:/tools/scrinia/scri.exe",
          "serve",
          "--workspace-root",
          "C:/projects/my-project"
        ],
        "protocol": "legacy",
        "codemode": false
      }
    }
  }
}
```

`protocol: "legacy"` selects the MCP transport supported by Scrinia's SDK.
`codemode: false` exposes its memory tools directly. OpenCode V2 uses `mcp.servers` for native
configuration; existing V1 `mcp.scrinia` configuration can be normalized by OpenCode during
migration. See its [MCP configuration reference](https://opencode.ai/docs/mcp-servers/).

The explicit workspace root keeps the MCP tools on the same project as the plugin. Use the
worktree's path when configuring a worktree. Avoid a global configuration pinned to one project
if you use OpenCode in several projects. `scri serve` prepares the built-in embedding model when
needed; add `--no-auto-setup` to the command array to suppress that download. See
[getting started](getting-started.md#4-connect-an-mcp-client).

After reloading OpenCode, check the MCP connection and confirm that Scrinia's `guide`, `remember`,
`recall`, and `search` tools are available. The MCP connection works independently of the optional
plugin.

## V2 plugin behavior

The V2 plugin adds `scri restore --hook --client opencode` output and prompt-specific
`scri hint --client opencode` guidance to outgoing system context. It uses the workspace directory
provided by OpenCode for that plugin instance, including an explicit `--workspace-root`, and
sends the user prompt through standard input. It does not rewrite saved user messages or create
synthetic conversation turns.

Restore output is cached per session; the latest prompt's hint is reused for repeated model
requests in that turn. Each CLI call has a five-second timeout and bounded output. A failed call
contributes no context and does not block the model request. No model is called by the plugin.

To disable only the optional OpenCode context plugin, remove the Scrinia-managed
`.opencode/plugin/scrinia.ts` file from this project. MCP configuration is separate.

For broader removal, `scri setup --uninstall-hooks --workspace-root /path/to/your/project`
removes workspace artifacts and user-global hooks for detected clients. It also removes the
shared `scrinia-memory` skill when Codex is detected. Add `--project` to target other clients'
project hooks instead of their global hooks; the shared skill is still removed.

Keep only one active Scrinia plugin for a project; move backups outside OpenCode's plugin
discovery directories.
