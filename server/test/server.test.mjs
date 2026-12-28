import assert from "node:assert/strict";
import { test } from "node:test";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { connect, fakeUnity, tempProject } from "./helpers.mjs";

const idle = { playing: false, busy: false, refreshId: "", compileFailed: false, compileErrors: [], activeScene: "Assets/Main.unity", scenes: [] };
const task = (id, extra = {}) => ({ id, title: id, description: id, ...extra });

test("parallel server processes never hand out a task twice", async (t) => {
  const project = tempProject(t);
  const sessions = await Promise.all(Array.from({ length: 4 }, () => connect(t, project)));
  const ids = Array.from({ length: 40 }, (_, i) => `t${i}`);
  // Every second task fights for the same folder.
  await sessions[0].call("task_plan", { tasks: ids.map((id, i) => task(id, i % 2 ? { resources: ["Assets/Shared"] } : {})) });
  const taken = [];
  await Promise.all(
    sessions.map(async ({ call }, n) => {
      const { agent } = await call("team_join", { name: `w${n}` });
      for (;;) {
        const next = await call("task_next", { agent });
        if (next.allDone) return;
        if (!next.claimed) continue;
        taken.push(next.claimed.id);
        const { locks } = await call("team_status", {});
        assert.ok(locks.filter((l) => l.resource === "Assets/Shared").length <= 1);
        await call("task_update", { agent, task: next.claimed.id, status: "done" });
      }
    }),
  );
  assert.deepEqual(taken.toSorted(), ids.toSorted());
  const team = JSON.parse(readFileSync(join(project, ".unity-mcp", "team.json"), "utf8"));
  assert.deepEqual([team.done, team.total, team.agents.length], [40, 40, 4], "the Unity window sees the final state");
});

test("locks protect scene branches across sessions", async (t) => {
  const project = tempProject(t);
  const unity = await fakeUnity(t, project, { status: () => idle, edit: () => ({ results: [] }) });
  const [one, two] = await Promise.all([connect(t, project), connect(t, project)]);
  const { agent } = await one.call("team_join", { name: "level" });
  await one.call("lock", { agent, action: "acquire", resources: ["Assets/Main.unity#Level"] });
  const edit = (op) => two.call("unity_edit", { ops: [op] });

  await assert.rejects(edit({ op: "transform", path: "Level/Tree", position: [0, 0, 0] }), /locked by level-/);
  await assert.rejects(edit({ op: "move", path: "Player", parent: "Level" }), /locked/);
  await assert.rejects(edit({ op: "rename", path: "Player", name: "Level" }), /locked/);
  assert.ok(!unity.calls.some((c) => c.command === "edit"));
  await edit({ op: "delete", path: "Player" });
  await one.call("unity_edit", { agent, ops: [{ op: "delete", path: "Level/Tree" }] });
  assert.equal(unity.calls.at(-1).params.scene, "Assets/Main.unity");
});

test("prefabs and assets are protected by locks too", async (t) => {
  const project = tempProject(t);
  const unity = await fakeUnity(t, project, { edit: () => ({}), edit_assets: () => ({}), status: () => idle });
  const { call } = await connect(t, project);
  const { agent } = await call("team_join", { name: "art" });
  await call("lock", { agent, action: "acquire", resources: ["Assets/Orc.prefab#Orc/Hand", "Assets/Art", "Assets/Data/Axe.asset"] });
  const edit = (path) => call("unity_edit", { prefab: "Assets/Orc.prefab", ops: [{ op: "delete", path }] });
  await assert.rejects(edit("Orc/Hand/Finger"), /locked by art-/);
  await edit("Orc/Foot");
  assert.equal(unity.calls.at(-1).params.prefab, "Assets/Orc.prefab");
  const assets = (op) => call("unity_edit_assets", { ops: [op] });
  await assert.rejects(assets({ op: "create_material", asset: "Assets/Art/New.mat" }), /locked by art-/);
  await assert.rejects(assets({ op: "move", asset: "Assets/x.png", to: "Assets/Art/x.png" }), /locked by art-/);
  await assert.rejects(assets({ op: "delete", asset: "Assets/Data" }), /locked by art-/);
  await assets({ op: "copy", asset: "Assets/Data/Axe.asset", to: "Assets/Axe2.asset" });
});

test("task_next waits for work that others are about to free", async (t) => {
  const project = tempProject(t);
  const [one, two] = await Promise.all([connect(t, project), connect(t, project)]);
  const { agent: a } = await one.call("team_join", { name: "a" });
  const { agent: b } = await two.call("team_join", { name: "b" });
  await one.call("task_plan", { tasks: [task("first"), task("second", { dependsOn: ["first"] })] });
  await one.call("task_next", { agent: a });
  const at_once = await two.call("task_next", { agent: b });
  assert.equal(at_once.claimed, null);
  const waiting = two.call("task_next", { agent: b, wait: 20 });
  await new Promise((r) => setTimeout(r, 500));
  await one.call("task_update", { agent: a, task: "first", status: "done", result: "ready" });
  assert.equal((await waiting).claimed.id, "second");
  const started = Date.now();
  await two.call("task_update", { agent: b, task: "second", status: "done" });
  assert.equal((await two.call("task_next", { agent: b, wait: 20 })).allDone, true);
  assert.ok(Date.now() - started < 3000, "does not wait when everything is done");
});

test("compile waits through a script reload and reports errors", async (t) => {
  const project = tempProject(t);
  let state = idle;
  const unity = await fakeUnity(t, project, {
    status: () => state,
    refresh: ({ id }) => {
      state = { ...idle, refreshId: id, busy: true };
      setTimeout(async () => {
        await unity.stop();
        await new Promise((r) => setTimeout(r, 700));
        state = { ...idle, refreshId: id, compileFailed: true, compileErrors: ["A.cs(1,1): error CS1002"] };
        await unity.listen();
      }, 400);
      return true;
    },
  });
  const { call } = await connect(t, project);
  assert.deepEqual(await call("unity_compile"), { ok: false, errors: ["A.cs(1,1): error CS1002"] });
  assert.equal(unity.calls.filter((c) => c.command === "refresh").length, 1);
});

test("interrupted reads are repeated, interrupted edits are not", async (t) => {
  const project = tempProject(t);
  const drop = (req) => void req.socket.destroy();
  let reads = 0;
  let edits = 0;
  let deferred = 0;
  await fakeUnity(t, project, {
    status: () => idle,
    console: (_, req) => (reads++ ? { entries: [] } : drop(req)),
    edit: (_, req) => (edits++, drop(req)),
    open_scene: () => (deferred++ ? { opened: "x" } : { raw: { ok: false, retry: true, error: "reloading" } }),
  });
  const { call } = await connect(t, project);
  await call("unity_console");
  assert.equal(reads, 2);
  await assert.rejects(call("unity_edit", { ops: [{ op: "delete", path: "X" }] }), /unknown whether "edit" took effect/);
  assert.equal(edits, 1);
  await call("unity_open_scene", { scene: "Assets/B.unity" });
  assert.equal(deferred, 2);
});

test("a playtest blocks other agents, returns images and opens the gate", async (t) => {
  const project = tempProject(t);
  let finish = false;
  await fakeUnity(t, project, {
    status: () => idle,
    edit: () => ({}),
    playtest_start: () => true,
    playtest_status: () =>
      finish
        ? { state: "finished", report: { passed: true, steps: [], images: [{ label: "End", image: "aGk=", mime: "image/jpeg" }] } }
        : { state: "running" },
  });
  const [one, two] = await Promise.all([connect(t, project), connect(t, project)]);
  const { agent } = await one.call("team_join", { name: "qa" });
  await one.call("task_plan", { tasks: [task("jump", { requiresPlaytest: true })] });
  await one.call("task_next", { agent });
  await assert.rejects(one.call("task_update", { agent, task: "jump", status: "done" }), /passing playtest/);

  const running = one.raw("unity_playtest", { agent, steps: [{ do: "hold", keys: ["space"], seconds: 0.2 }] });
  await new Promise((r) => setTimeout(r, 300));
  const edit = () => two.call("unity_edit", { ops: [{ op: "delete", path: "X" }] });
  await assert.rejects(edit(), /"editor" is locked by qa-/);
  finish = true;
  const { content } = await running;
  assert.equal(JSON.parse(content[0].text).passed, true);
  assert.deepEqual(content.slice(1), [
    { type: "text", text: "End" },
    { type: "image", data: "aGk=", mimeType: "image/jpeg" },
  ]);
  await edit();
  assert.equal((await one.call("task_update", { agent, task: "jump", status: "done" })).status, "done");
});

test("a playtest that cannot start releases the editor", async (t) => {
  const project = tempProject(t);
  await fakeUnity(t, project, {
    playtest_start: () => ({ raw: { ok: false, error: "Scripts do not compile." } }),
    playtest_stop: () => false,
  });
  const { call } = await connect(t, project);
  await assert.rejects(call("unity_playtest", { steps: [{ do: "wait", seconds: 1 }] }), /do not compile/);
  assert.deepEqual((await call("team_status")).locks, []);
});

test("without Unity the board works and Unity tools explain themselves", async (t) => {
  const { client, call } = await connect(t, tempProject(t));
  await call("team_join", { name: "a" });
  await assert.rejects(call("unity_status"), /editor is not running/);
  assert.equal((await client.listTools()).tools.length, 25);
  const prompt = await client.getPrompt({ name: "team", arguments: { goal: "a jump" } });
  assert.match(prompt.messages[0].content.text, /a jump/);
});
