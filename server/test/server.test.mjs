import assert from "node:assert/strict";
import { test } from "node:test";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { connect, tempProject } from "./helpers.mjs";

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

test("without Unity the board works and Unity tools explain themselves", async (t) => {
  const { client, call } = await connect(t, tempProject(t));
  await call("team_join", { name: "a" });
  await assert.rejects(call("unity_status"), /editor is not running/);
  assert.equal((await client.listTools()).tools.length, 25);
  const prompt = await client.getPrompt({ name: "team", arguments: { goal: "a jump" } });
  assert.match(prompt.messages[0].content.text, /a jump/);
});
