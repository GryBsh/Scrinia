# OpenCode v2 compatibility implementation plan

> Historical plan, preserved during repository cleanup on 2026-12-02. The original
> instructions, status statements and unchecked tasks below record the plan at its
> stated date; they are not a current work queue, completion evidence, or authorization
> to execute it. Consult the current release assessment and later implementation history
> before reusing any proposed step.

> For agentic workers: implement each owned task with regression tests and independent review. Preserve unrelated dirty files. No commits, publication, or benchmark execution are authorized by this task.

**Goal:** Make Scrinia setup and its memory plugin work with installed OpenCode 2.2.7, checking the stable v2 API against current upstream. Repair the existing local Scrinia plugin after verification.

**Architecture:** Keep the existing v1 template available and select the v2 template after a bounded CLI version probe. The v2 plugin uses Plugin.define and the session context hook: inject ephemeral system context, leave persisted user prompts alone, run scri asynchronously with explicit workspace and stdin, and bound process lifetime/output. Existing MCP configuration, AGENTS.md, and skills remain compatible.

**Tech stack:** Existing .NET 10 installer and TypeScript plugin, OpenCode v2 plugin API, Node child_process, Bun/TypeScript contract tests, isolated local OpenCode checks.

## Scope and decisions

- Installed OpenCode is 2.2.7; upstream v2.2.7 commit is fedc6f208aa2bd54c1019227214568083f6380ad. Validate shared contracts against latest v2 as well.
- Preserve v1 installation support rather than making an unannounced breaking installer change. Keep the existing singular .opencode/plugin path: v2 supports it.
- Do not add automatic MCP configuration editing in this task; validate and document the supported configuration shape.
- Preserve user-authored plugin files; report stale generated content as drift. The installed global port is backed up before any scoped repair.
- Restore context once per session and reuse it in outgoing context; hints follow the latest user text. Cache/session state must be bounded and isolated.
- Use location.directory, not project.canonical, to select the workspace. Never shell-expand prompt text or put it in command arguments.
- V2 context edits affect model requests, not durable user messages. No synthetic messages or unsolicited agent runs.
- Fail silently on CLI timeout, spawn failure, nonzero exit, or excessive output; clean up children and hook registration on unload.
- Do not install node_modules under the production embedded plugins tree, whose recursive *.ts glob would embed dependency declarations.

## Task 1: v2 plugin and behavioral tests

Own src/Scrinia.Mcp/plugins/opencode/scrinia-v2.ts and tests/opencode-plugin. Use Plugin.define with a context hook, explicit executable placeholder, bounded async child processes, stdin prompt envelope, and context.system text parts. Verify startup restore, per-turn hints, unchanged messages, workspace paths with spaces, special/Unicode input, silent failures, bounded output/lifetime, cleanup, and session isolation. Use isolated test dependencies outside the embedded-resource tree. Record failing reproduction before implementation.

## Task 2: installer version selection and drift

Own OpenCodePluginWriter.cs and its focused C# tests. Probe version via IProcessRunner with a timeout; select existing v1 or new v2 resource; fail without overwriting on unknown/failed probe. Preserve unmarked files. Compare complete expected generated content for drift, including after a v1-to-v2 upgrade. Escape embedded executable literals correctly. Preserve uninstall behavior and cover it with regression tests.

## Task 3: integration, local repair, and review

Update plugin development metadata/docs and obsolete tests as needed without packaging test dependencies. Run focused .NET integration tests plus behavioral TypeScript tests. Type-check against pinned supported API. Exercise the actual installed OpenCode server in an isolated home/config/workspace with local fixtures; do not call a real model. Validate MCP tool discovery and hook invocation. Review changed .NET and TypeScript behavior independently. Back up only the local Scrinia plugin files, repair those files after tests, and verify the deployed plugin without restarting the user's service unless needed and authorized. Keep all benchmark work paused.

## Completion evidence

Record exact OpenCode/package versions, commands, test counts, runtime checks, deployment scope, and any remaining limits under artifacts/opencode-v2-20261130. Source changes stay uncommitted unless requested.
