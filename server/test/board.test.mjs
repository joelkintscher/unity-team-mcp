import assert from "node:assert/strict";
import { test } from "node:test";
import { Board } from "../dist/board.js";
import { normalizeResource, overlaps } from "../dist/resources.js";

const LEASE = 1000;
function setup(t) {
  const clock = { now: 1_000_000 };
  const board = new Board(":memory:", LEASE, () => clock.now);
  t.after(() => board.close());
  return { board, clock };
}
const task = (id, extra = {}) => ({ id, title: id, description: id, ...extra });

test("resources overlap along the hierarchy only", () => {
  const scene = "Assets/Main.unity";
  assert.ok(overlaps(scene, `${scene}#Level/Enemies`));
  assert.ok(overlaps(`${scene}#Level`, `${scene}#Level/Enemies`));
  assert.ok(overlaps("Assets/Scripts", "assets/scripts/Player.cs"));
  assert.ok(!overlaps(`${scene}#Level`, `${scene}#Level2`));
  assert.ok(!overlaps(`${scene}#Enemy`, `${scene}#Enemy[1]`));
  assert.ok(!overlaps("Assets/Script", "Assets/Scripts"));
  assert.equal(normalizeResource(".\\Assets\\A\\"), "Assets/A");
  assert.equal(normalizeResource(`${scene}#A[0]/B[0]`), `${scene}#A/B`);
  for (const bad of ["", "/etc", "C:\\x", "Assets/../../x"]) assert.throws(() => normalizeResource(bad));
});

test("plan reports waves, contention and the critical path", (t) => {
  const { board } = setup(t);
  const plan = board.plan([
    task("api", { resources: ["Assets/Scripts/Api"] }),
    task("player", { dependsOn: ["api"], resources: ["Assets/Main.unity#Player"] }),
    task("enemies", { dependsOn: ["api"], resources: ["Assets/Main.unity#Enemies"] }),
    task("lighting", { dependsOn: ["api"], resources: ["Assets/Main.unity"] }),
    task("qa", { dependsOn: ["player", "enemies", "lighting"] }),
  ]);
  // "lighting" needs the whole scene, so it cannot run next to the two scene branches.
  assert.deepEqual(plan.waves, [["api"], ["enemies", "player"], ["lighting"], ["qa"]]);
  assert.equal(plan.suggestedAgents, 2);
  assert.equal(plan.criticalPath.length, 3);
  assert.ok(plan.contention.some((c) => c.tasks.includes("lighting")));
});

test("invalid plans leave nothing behind", (t) => {
  const { board } = setup(t);
  assert.throws(() => board.plan([task("a", { dependsOn: ["b"] }), task("b", { dependsOn: ["a"] })]), /cycle/);
  assert.throws(() => board.plan([task("a", { dependsOn: ["x"] })]), /unknown/);
  assert.throws(() => board.plan([task("a"), task("a")]), /already exists/);
  assert.equal(board.status().tasks.length, 0);
});

test("claiming respects dependencies, roles and locks, and hands results over", (t) => {
  const { board } = setup(t);
  const a = board.join("A", "code");
  const b = board.join("B", "art");
  board.plan([
    task("base", { resources: ["Assets/Main.unity#Level"] }),
    task("same", { resources: ["Assets/Main.unity#Level/Tree"] }),
    task("next", { dependsOn: ["base"] }),
    task("shader", { role: "shader" }),
  ]);
  assert.equal(board.claim(a).claimed.id, "base");
  assert.equal(board.claim(a).claimed.id, "base", "claiming again returns the current task");
  const blocked = board.claim(b);
  assert.equal(blocked.claimed, null);
  assert.equal(blocked.allDone, false);
  for (const r of [/same: .*locked by a-/, /next: waits for base \(active\)/, /shader: needs role/]) assert.match(blocked.reason, r);
  assert.throws(() => board.update(b, "base", "done"), /belongs to a-/);
  board.update(a, "base", "done", "Level is under /Level");
  const next = board.claim(b, "next");
  assert.deepEqual(next.handoffs, [{ task: "base", title: "base", result: "Level is under /Level" }]);
  assert.equal(board.claim(a).claimed.id, "same");
});

test("work of a silent agent is freed, active agents keep theirs", (t) => {
  const { board, clock } = setup(t);
  const a = board.join("a");
  const b = board.join("b");
  board.plan([task("x", { resources: ["Assets/X"] })]);
  board.claim(a);
  clock.now += LEASE - 1;
  board.heartbeat(a);
  clock.now += LEASE - 1;
  assert.equal(board.claim(b).claimed, null);
  clock.now += LEASE + 1;
  assert.equal(board.claim(b).claimed.id, "x");
  assert.throws(() => board.update(a, "x", "done"), /belongs to b-/);
});

test("a failed task blocks its dependents until it is reopened", (t) => {
  const { board } = setup(t);
  const a = board.join("a");
  const b = board.join("b");
  board.plan([task("x"), task("y", { dependsOn: ["x"] })]);
  board.claim(a);
  board.update(a, "x", "failed", "no idea");
  assert.match(board.claim(b).reason, /waits for x \(failed\)/);
  board.update(b, "x", "open");
  assert.equal(board.claim(b).claimed.id, "x");
});

test("the playtest gate only accepts a pass from the assignee after claiming", (t) => {
  const { board, clock } = setup(t);
  const a = board.join("a");
  const b = board.join("b");
  board.plan([task("x", { requiresPlaytest: true })]);
  board.recordPlaytest("p0", a, true);
  clock.now += 1;
  board.claim(a);
  board.recordPlaytest("p1", b, true);
  board.recordPlaytest("p2", a, false);
  assert.throws(() => board.update(a, "x", "done"), /requires a passing playtest/);
  board.recordPlaytest("p3", a, true);
  board.update(a, "x", "done");
  assert.equal(board.claim(b).allDone, true);
});

test("writes are refused on foreign locks only", (t) => {
  const { board } = setup(t);
  const a = board.join("a");
  const b = board.join("b");
  board.lock(a, ["Assets/Main.unity#Player"]);
  board.assertWritable(a, ["Assets/Main.unity#Player/Gun"]);
  board.assertWritable(b, ["Assets/Main.unity#Enemy"]);
  assert.throws(() => board.assertWritable(b, ["Assets/Main.unity#Player/Gun"]), /locked by a-/);
  assert.deepEqual(board.unlock(b, ["Assets/Main.unity#Player"]), []);
  assert.deepEqual(board.unlock(a, ["assets/main.unity#player"]), ["assets/main.unity#player"]);
  board.assertWritable(b, ["Assets/Main.unity#Player/Gun"]);
  assert.throws(() => board.assertWritable("ghost", []), /team_join/);
});

test("clear keeps finished tasks that unfinished ones build on", (t) => {
  const { board } = setup(t);
  const a = board.join("a");
  board.plan([task("old"), task("x", { dependsOn: ["old"] }), task("y", { dependsOn: ["x"] })]);
  for (const id of ["old", "x"]) (board.claim(a), board.update(a, id, "done", id));
  assert.deepEqual(board.clear(false), ["old"]);
  assert.deepEqual(board.claim(a).handoffs, [{ task: "x", title: "x", result: "x" }]);
});
