import { afterEach, describe, expect, test } from "bun:test";
import { execFileSync } from "node:child_process";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { mkdtemp, rm } from "node:fs/promises";
import { dirname, join, resolve } from "node:path";
import { pathToFileURL } from "node:url";
import type { Plugin } from "@opencode/plugin";

const root = resolve(import.meta.dir, "../..");
const templatePath = join(root, "src/Scrinia.Mcp/plugins/opencode/scrinia-v2.ts");
const legacyPath = join(root, "src/Scrinia.Mcp/plugins/opencode/scrinia.ts");
const runtimeRoot = join(import.meta.dir, "node_modules/.scrinia-test-runtime");
const workspaceRoot = join(root, "artifacts/opencode-plugin-tests");
const node = execFileSync("node", ["-p", "process.execPath"], { encoding: "utf8", windowsHide: true }).trim();
mkdirSync(runtimeRoot, { recursive: true });
mkdirSync(workspaceRoot, { recursive: true });

type ContextEvent = {
  sessionID: string;
  system: Array<{ type: "text"; text: string }>;
  messages: Array<{ role: string; content: Array<{ type: string; text?: string }> }>;
};
type ChildMode = { output?: string; exitCode?: number; hang?: boolean; size?: number; delay?: number; echoPrompt?: boolean };
type RecordedCall = { phase: string; command: string; args: string[]; cwd: string; stdin?: string; pid: number };

const childFixture = `
const fs = require("node:fs");
const path = require("node:path");
const command = path.basename(process.argv[1]);
const settings = JSON.parse(fs.readFileSync("fixture.json", "utf8"));
const mode = settings[command] || {};
const record = { command, args: process.argv.slice(2), cwd: process.cwd(), pid: process.pid };
fs.appendFileSync("calls.jsonl", JSON.stringify({ phase: "started", ...record }) + "\\n");
let input = "";
process.stdin.setEncoding("utf8");
process.stdin.on("data", data => input += data);
process.stdin.on("end", () => {
  fs.appendFileSync("calls.jsonl", JSON.stringify({ phase: "input", ...record, stdin: input }) + "\\n");
  if (mode.hang) { setInterval(() => {}, 1000); return; }
  setTimeout(() => {
    const text = mode.size ? "x".repeat(mode.size) : mode.echoPrompt ? JSON.parse(input).prompt : (mode.output || "");
    process.stdout.write(text, () => process.exit(mode.exitCode || 0));
  }, mode.delay || 0);
});
`;

const cleanup: Array<() => Promise<void>> = [];
afterEach(async () => {
  while (cleanup.length) await cleanup.pop()!();
});

async function waitUntil(check: () => boolean, timeout = 2500) {
  const deadline = Date.now() + timeout;
  while (!check()) {
    if (Date.now() >= deadline) throw new Error("Fixture condition did not arrive before its deadline");
    await Bun.sleep(20);
  }
}

function alive(pid: number) {
  try { process.kill(pid, 0); return true; } catch { return false; }
}

async function fixture(options: { executable?: string; template?: string } = {}) {
  const directory = await mkdtemp(join(workspaceRoot, "workspace with spaces "));
  const moduleDirectory = await mkdtemp(join(runtimeRoot, "plugin-"));
  const modulePath = join(moduleDirectory, "plugin.ts");
  const template = readFileSync(options.template ?? templatePath, "utf8");
  writeFileSync(modulePath, template.replaceAll("$$__SCRI__$$", JSON.stringify(options.executable ?? node).slice(1, -1)));
  writeFileSync(join(directory, "restore"), childFixture);
  writeFileSync(join(directory, "hint"), childFixture);
  const configure = (restore: ChildMode = { output: "RESTORED MEMORY" }, hint: ChildMode = { output: "MEMORY HINT" }) =>
    writeFileSync(join(directory, "fixture.json"), JSON.stringify({ restore, hint }));
  configure();
  const calls = (): RecordedCall[] => existsSync(join(directory, "calls.jsonl"))
    ? readFileSync(join(directory, "calls.jsonl"), "utf8").trim().split("\n").filter(Boolean).map(line => JSON.parse(line))
    : [];
  let hook: ((event: ContextEvent) => Promise<void> | void) | undefined;
  let disposals = 0;
  let stop: (() => Promise<void> | void) | undefined;
  const names: string[] = [];
  const imported = await import(pathToFileURL(modulePath).href);
  const plugin = imported.default as Plugin.Plugin | undefined;
  cleanup.push(async () => {
    await stop?.();
    // Both directories are uniquely created below this test's fixed workspace roots.
    for (const [target, base] of [[directory, workspaceRoot], [moduleDirectory, runtimeRoot]]) {
      if (dirname(resolve(target)) !== resolve(base)) throw new Error("Refusing out-of-fixture cleanup");
      await rm(target, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
    }
  });
  const start = async () => {
    if (!plugin) throw new Error("No OpenCode v2 default plugin export");
    stop = (await plugin.setup({
      location: { directory, project: { directory: "wrong-project", canonical: "wrong-canonical" } },
      session: {
        hook: async (name: string, callback: typeof hook) => {
          names.push(name);
          hook = callback;
          return { dispose: async () => { disposals++; } };
        },
      },
    } as unknown as Plugin.Context)) || undefined;
  };
  return {
    directory, plugin, configure, calls, names, start,
    invoke: async (event: ContextEvent) => {
      if (!hook) throw new Error("No context hook registered");
      await hook(event);
    },
    stop: async () => { const current = stop; stop = undefined; await current?.(); },
    disposals: () => disposals,
  };
}

function event(text = "Please commit and push", sessionID = "session-one"): ContextEvent {
  return {
    sessionID,
    system: [{ type: "text", text: "BASELINE" }],
    messages: [{ role: "user", content: [{ type: "text", text }] }],
  };
}

describe("OpenCode v2 plugin export", () => {
  test("provides the default Plugin.define object expected by v2", async () => {
    const f = await fixture({ template: existsSync(templatePath) ? templatePath : legacyPath });
    expect(f.plugin).toBeDefined();
    expect(f.plugin?.id).toBe("scrinia");
    expect(typeof f.plugin?.setup).toBe("function");
  });
});

const behavior = existsSync(templatePath) ? describe : describe.skip;
behavior("OpenCode v2 context hook with real child processes", () => {
  test("registers only context and injects restore/hint without modifying message history", async () => {
    const f = await fixture();
    await f.start();
    const request = event();
    const original = structuredClone(request.messages);
    await f.invoke(request);
    expect(f.names).toEqual(["context"]);
    expect(request.messages).toEqual(original);
    expect(request.system).toEqual([
      { type: "text", text: "BASELINE" },
      { type: "text", text: "RESTORED MEMORY" },
      { type: "text", text: "MEMORY HINT" },
    ]);
    const inputs = f.calls().filter(call => call.phase === "input");
    expect(inputs).toHaveLength(2);
    const restore = inputs.find(call => call.command === "restore")!;
    const hint = inputs.find(call => call.command === "hint")!;
    expect(restore.args).toEqual(["--hook", "--client", "opencode", "--workspace-root", f.directory]);
    expect(hint.args).toEqual(["--client", "opencode", "--workspace-root", f.directory]);
    expect(restore.cwd).toBe(f.directory);
    expect(hint.cwd).toBe(f.directory);
    expect(JSON.parse(hint.stdin!)).toEqual({ prompt: "Please commit and push" });
  });

  test("passes Unicode and shell metacharacters through stdin rather than argv or a filename", async () => {
    const f = await fixture();
    await f.start();
    const text = '{not JSON} commit "quoted" & echo unsafe | $(whoami) `value`\n日本語 🧠';
    await f.invoke(event(text));
    const hint = f.calls().find(call => call.command === "hint" && call.phase === "input")!;
    expect(JSON.parse(hint.stdin!)).toEqual({ prompt: text });
    expect(hint.args).not.toContain(text);
  });

  test("uses only the most recent user message and joins its text parts", async () => {
    const f = await fixture();
    await f.start();
    const request = event("old prompt");
    request.messages.push(
      { role: "assistant", content: [{ type: "text", text: "ignore me" }] },
      { role: "user", content: [{ type: "image", text: "ignore image" }, { type: "text", text: "new" }, { type: "text", text: "push" }] },
      { role: "assistant", content: [{ type: "text", text: "tool loop" }] },
    );
    await f.invoke(request);
    const hint = f.calls().find(call => call.command === "hint" && call.phase === "input")!;
    expect(JSON.parse(hint.stdin!)).toEqual({ prompt: "new\npush" });
  });

  test("does not reuse an older prompt for a new user message with no text", async () => {
    const f = await fixture();
    await f.start();
    const request = event("old commit request");
    request.messages.push({ role: "user", content: [{ type: "image" }] });
    await f.invoke(request);
    expect(f.calls().filter(call => call.command === "hint")).toHaveLength(0);
    expect(request.system.map(part => part.text)).toEqual(["BASELINE", "RESTORED MEMORY"]);
  });

  test("reuses restore and same-prompt hints during tool loops, including concurrent callbacks", async () => {
    const f = await fixture();
    f.configure({ output: "RESTORED MEMORY", delay: 100 }, { output: "MEMORY HINT", delay: 100 });
    await f.start();
    const first = event();
    const second = event();
    await Promise.all([f.invoke(first), f.invoke(second)]);
    const third = event();
    await f.invoke(third);
    expect(first.system).toEqual(second.system);
    expect(second.system).toEqual(third.system);
    expect(f.calls().filter(call => call.phase === "input")).toHaveLength(2);
    await f.invoke(event("new prompt"));
    expect(f.calls().filter(call => call.phase === "input" && call.command === "restore")).toHaveLength(1);
    expect(f.calls().filter(call => call.phase === "input" && call.command === "hint")).toHaveLength(2);
  });

  test("separates sessions and plugin workspace instances", async () => {
    const a = await fixture();
    const b = await fixture();
    a.configure({ output: "A restore" }, { output: "A hint" });
    b.configure({ output: "B restore" }, { output: "B hint" });
    await Promise.all([a.start(), b.start()]);
    const one = event("commit", "same-id");
    const two = event("push", "same-id");
    await Promise.all([a.invoke(one), b.invoke(two)]);
    expect(one.system.map(part => part.text)).toEqual(["BASELINE", "A restore", "A hint"]);
    expect(two.system.map(part => part.text)).toEqual(["BASELINE", "B restore", "B hint"]);
    await a.invoke(event("commit", "other-id"));
    expect(a.calls().filter(call => call.phase === "input" && call.command === "restore")).toHaveLength(2);
    expect(b.calls().filter(call => call.phase === "input" && call.command === "restore")).toHaveLength(1);
  });

  test("concurrent different prompts retain their own hint results", async () => {
    const f = await fixture();
    f.configure({ output: "RESTORED MEMORY", delay: 100 }, { echoPrompt: true, delay: 100 });
    await f.start();
    const first = event("first commit request");
    const second = event("second push request");
    await Promise.all([f.invoke(first), f.invoke(second)]);
    expect(first.system.map(part => part.text)).toEqual(["BASELINE", "RESTORED MEMORY", "first commit request"]);
    expect(second.system.map(part => part.text)).toEqual(["BASELINE", "RESTORED MEMORY", "second push request"]);
    expect(f.calls().filter(call => call.phase === "input" && call.command === "restore")).toHaveLength(1);
    expect(f.calls().filter(call => call.phase === "input" && call.command === "hint")).toHaveLength(2);
  });

  test("does not duplicate already-injected context if the same event is processed again", async () => {
    const f = await fixture();
    await f.start();
    const request = event();
    await f.invoke(request);
    await f.invoke(request);
    expect(request.system.map(part => part.text)).toEqual(["BASELINE", "RESTORED MEMORY", "MEMORY HINT"]);
  });

  test.each([
    ["restore failure", { output: "BAD", exitCode: 1 }, { output: "HINT" }, "HINT"],
    ["hint failure", { output: "RESTORE" }, { output: "BAD", exitCode: 1 }, "RESTORE"],
  ] as const)("preserves valid context despite %s", async (_name, restore, hint, expected) => {
    const f = await fixture();
    f.configure(restore, hint);
    await f.start();
    const request = event();
    await f.invoke(request);
    expect(request.system.map(part => part.text)).toEqual(["BASELINE", expected]);
  });

  test("bounds retained session state to 64 sessions", async () => {
    const f = await fixture();
    await f.start();
    for (let n = 0; n < 65; n++) await f.invoke(event("", `session-${n}`));
    await f.invoke(event("", "session-0"));
    expect(f.calls().filter(call => call.phase === "input" && call.command === "restore")).toHaveLength(66);
  }, 60000);

  test.each([
    ["empty output", {}, {}],
    ["nonzero exit with misleading stdout", { output: "DO NOT INJECT", exitCode: 3 }, { output: "DO NOT INJECT", exitCode: 2 }],
    ["oversize output", { size: 1024 * 1024 }, { size: 1024 * 1024 }],
  ] as const)("is silent on %s", async (_name, restore, hint) => {
    const f = await fixture();
    f.configure(restore, hint);
    await f.start();
    const request = event();
    const original = structuredClone(request);
    await f.invoke(request);
    expect(request).toEqual(original);
  });

  test("is silent when the executable cannot be started", async () => {
    const f = await fixture({ executable: join(workspaceRoot, "no such executable.exe") });
    await f.start();
    const request = event();
    const original = structuredClone(request);
    await f.invoke(request);
    expect(request).toEqual(original);
  });

  test("bounds a hung CLI to five seconds and reaps both children", async () => {
    const f = await fixture();
    f.configure({ hang: true }, { hang: true });
    await f.start();
    const request = event();
    const started = Date.now();
    await f.invoke(request);
    expect(Date.now() - started).toBeLessThan(8000);
    expect(request.system.map(part => part.text)).toEqual(["BASELINE"]);
    const pids = f.calls().filter(call => call.phase === "started").map(call => call.pid);
    expect(pids).toHaveLength(2);
    await waitUntil(() => pids.every(pid => !alive(pid)));
  }, 12000);

  test("cleanup aborts in-flight children, disposes the hook, and prevents later injection", async () => {
    const f = await fixture();
    f.configure({ hang: true }, { hang: true });
    await f.start();
    const request = event();
    const work = f.invoke(request);
    await waitUntil(() => f.calls().filter(call => call.phase === "input").length === 2);
    const pids = f.calls().filter(call => call.phase === "started").map(call => call.pid);
    const started = Date.now();
    await f.stop();
    await work;
    expect(Date.now() - started).toBeLessThan(2500);
    await waitUntil(() => pids.every(pid => !alive(pid)));
    expect(f.disposals()).toBe(1);
    expect(request.system.map(part => part.text)).toEqual(["BASELINE"]);
    await f.invoke(event("another prompt"));
    expect(f.calls().filter(call => call.phase === "started")).toHaveLength(2);
  });
});
