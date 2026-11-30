# OpenCode v2 plugin regression tests

Run from this directory with Node.js on PATH and Bun 1.3.14 or later:

```sh
bun install --ignore-scripts --frozen-lockfile
bun run typecheck
bun test plugin.test.ts
```

The test package pins the OpenCode 2.2.7 SDK. The generated plugin is imported
through that real SDK, and its registered context callback is exercised with
isolated workspaces and real Node child processes standing in for `scri`.
The suite covers stdout/exit errors, missing executables, five-second timeouts,
cleanup, bounded session caching, concurrent prompts, stdin transport, and
workspace isolation. It does not call a model or modify OpenCode configuration.

Tests generate temporary modules below this directory's ignored `node_modules`
and disposable workspaces below `artifacts/opencode-plugin-tests`.
They remove their own generated modules/workspaces after each test.

Keep dependencies here. Installing `node_modules` beside the production plugin
would cause the MCP project's recursive TypeScript resource glob to pick up
dependency files. The typecheck maps the SDK types from this test package without
copying dependencies into the production resource tree.

These tests exercise the plugin API boundary and child process behavior. The
separate OpenCode runtime smoke check verifies discovery, loading, and delivery
through the installed host; neither test substitutes for the other.
