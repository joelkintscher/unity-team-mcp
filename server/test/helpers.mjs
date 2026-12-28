import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const SERVER = join(dirname(fileURLToPath(import.meta.url)), "..", "dist", "index.js");

const cleanups = new WeakMap();

/** Like t.after, but last in, first out: Windows cannot delete a folder while a process still has files open in it. */
export function onEnd(t, cleanup) {
  let stack = cleanups.get(t);
  if (!stack) {
    cleanups.set(t, (stack = []));
    t.after(async () => {
      const errors = [];
      while (stack.length) await Promise.resolve().then(stack.pop()).catch((e) => errors.push(e));
      if (errors.length) throw errors[0];
    });
  }
  stack.push(cleanup);
}

export function tempProject(t) {
  const dir = mkdtempSync(join(tmpdir(), "unity-mcp-"));
  mkdirSync(join(dir, "ProjectSettings"));
  writeFileSync(join(dir, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 6000.0.0f1\n");
  mkdirSync(join(dir, ".unity-mcp"));
  onEnd(t, () => rmSync(dir, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 }));
  return dir;
}

/** One MCP client with its own server process, like one Claude session. */
export async function connect(t, project) {
  const client = new Client({ name: "test", version: "1" });
  await client.connect(
    new StdioClientTransport({
      command: process.execPath,
      args: ["--disable-warning=ExperimentalWarning", SERVER],
      env: { ...process.env, UNITY_PROJECT_PATH: project },
    }),
  );
  onEnd(t, () => client.close());
  const raw = (name, args = {}) => client.callTool({ name, arguments: args });
  const call = async (name, args) => {
    const r = await raw(name, args);
    if (r.isError) throw new Error(r.content[0].text);
    try {
      return JSON.parse(r.content[0].text);
    } catch {
      return r.content[0].text;
    }
  };
  return { client, raw, call };
}

/** Stands in for the Unity plugin and speaks the same protocol. */
export async function fakeUnity(t, project, handlers) {
  const calls = [];
  const token = "secret";
  let server;
  let port = 0;
  const listen = () =>
    new Promise((resolve) => {
      server = createServer(async (req, res) => {
        let body = "";
        for await (const chunk of req) body += chunk;
        if (req.headers.authorization !== `Bearer ${token}`) return res.writeHead(401).end('{"ok":false,"error":"Unauthorized."}');
        const { command, params } = JSON.parse(body);
        calls.push({ command, params });
        const answer = await handlers[command](params, req);
        if (answer !== undefined) res.end(JSON.stringify(answer?.raw ?? { ok: true, result: answer }));
      }).listen(port, "127.0.0.1", () => {
        port = server.address().port;
        resolve();
      });
    });
  const stop = () => new Promise((resolve) => (server.close(resolve), server.closeAllConnections()));
  await listen();
  writeFileSync(join(project, ".unity-mcp", "bridge.json"), JSON.stringify({ port, token, pid: process.pid }));
  onEnd(t, stop);
  return { calls, stop, listen };
}
