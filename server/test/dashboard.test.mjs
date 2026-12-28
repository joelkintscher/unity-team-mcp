import assert from "node:assert/strict";
import { mkdirSync, writeFileSync } from "node:fs";
import { request } from "node:http";
import { join } from "node:path";
import { test } from "node:test";
import { connect, fakeUnity, tempProject } from "./helpers.mjs";

const get = (url, headers = {}) =>
  new Promise((resolve, reject) => {
    request(url, { headers, agent: false }, (res) => {
      const chunks = [];
      res.on("data", (c) => chunks.push(c)).on("end", () => resolve({ status: res.statusCode, headers: res.headers, body: Buffer.concat(chunks).toString() }));
    }).on("error", reject).end();
  });

test("the dashboard shows the shared state and is hosted once per project", async (t) => {
  const project = tempProject(t);
  await fakeUnity(t, project, {
    status: () => ({ playing: false }),
    playtest_start: () => true,
    playtest_status: () => ({ state: "finished", report: { passed: false, reason: "fell", images: [{ label: "End", image: "aGk=", mime: "image/jpeg" }] } }),
    screenshot: () => ({ image: "aGk=", mime: "image/jpeg" }),
  });
  const [one, two] = await Promise.all([connect(t, project), connect(t, project)]);
  const other = await connect(t, tempProject(t));
  const { url } = await one.call("dashboard");
  assert.equal((await one.call("dashboard")).url, url);
  assert.equal((await two.call("dashboard")).url, url, "a second session finds the running one");
  assert.notEqual((await other.call("dashboard")).url, url, "another project gets its own");

  await two.call("task_plan", { tasks: [{ id: "a", title: "A", description: "do a" }] });
  const run = await two.call("unity_playtest", { steps: [{ do: "wait", seconds: 1 }] });
  mkdirSync(join(project, ".unity-mcp", "playtests", run.id), { recursive: true });
  writeFileSync(join(project, ".unity-mcp", "playtests", run.id, "0.jpg"), "jpg");

  const first = await get(`${url}api/state`);
  const state = JSON.parse(first.body);
  assert.equal(state.tasks[0].description, "do a");
  assert.equal(state.unity.connected, true);
  assert.equal(state.playtests[0].report.reason, "fell");
  assert.deepEqual(state.playtests[0].report.images, ["End"]);
  assert.equal((await get(`${url}api/state`, { "if-none-match": first.headers.etag })).status, 304);
  assert.equal((await get(`${url}playtests/${run.id}/0.jpg`)).body, "jpg");
  assert.equal((await get(`${url}api/view`)).body, "hi");
  assert.match((await get(url)).body, /<title>Unity MCP/);
});

test("the dashboard refuses foreign hosts and paths, and ends with its session", async (t) => {
  const { client, call } = await connect(t, tempProject(t));
  const { url } = await call("dashboard");
  assert.equal((await get(`${url}api/state`, { host: "evil.example" })).status, 403);
  assert.equal((await get(`${url}playtests/..%2F..%2Fboard/0.jpg`)).status, 404);
  assert.equal((await get(`${url}playtests/%2e%2e/0.jpg`)).status, 404);
  const { pid } = client.transport;
  // Only stdin closes here, as when the client quits: the page must not keep the process alive.
  client.transport._process.stdin.end();
  const deadline = Date.now() + 5000;
  const alive = () => {
    try {
      return process.kill(pid, 0);
    } catch {
      return false;
    }
  };
  while (alive() && Date.now() < deadline) await new Promise((r) => setTimeout(r, 50));
  assert.equal(alive(), false);
});
