import assert from "node:assert/strict";
import { existsSync, mkdirSync, readFileSync, rmSync, truncateSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { test } from "node:test";
import { unifiedDiff } from "../dist/diff.js";
import { History } from "../dist/history.js";
import { connect, tempProject } from "./helpers.mjs";

function setup(t) {
  const project = tempProject(t);
  const history = new History(project, join(project, ".unity-mcp"));
  return {
    project,
    history,
    read: (path) => readFileSync(join(project, path), "utf8"),
    exists: (path) => existsSync(join(project, path)),
    remove: (path) => rmSync(join(project, path), { recursive: true }),
    write: (path, content) => {
      mkdirSync(dirname(join(project, path)), { recursive: true });
      writeFileSync(join(project, path), content);
    },
  };
}

/** Applies a unified diff, checking every line it claims to know. */
function patch(before, diff) {
  const lines = before === "" ? [] : before.split("\n");
  const out = [];
  let at = 0;
  for (const line of diff === "" ? [] : diff.split("\n")) {
    const hunk = /^@@ -(\d+),(\d+) \+(\d+),(\d+) @@$/.exec(line);
    if (hunk) {
      while (at < Number(hunk[1]) - 1) out.push(lines[at++]);
      assert.equal(out.length, Number(hunk[3]) - 1);
    } else if (line[0] === "+") out.push(line.slice(1));
    else {
      assert.equal(line.slice(1), lines[at++]);
      if (line[0] === " ") out.push(line.slice(1));
    }
  }
  return [...out, ...lines.slice(at)].join("\n");
}

test("diffs rebuild the new text for random changes", () => {
  let seed = 7;
  const random = (n) => (seed = (seed * 48271) % 2147483647) % n;
  for (let round = 0; round < 400; round++) {
    const a = Array.from({ length: random(30) }, () => "abcdef"[random(6)]);
    const b = a.flatMap((l) => (random(6) === 0 ? [] : random(6) === 0 ? [l, "new"] : [l]));
    const [before, after] = [a.join("\n"), b.join("\n")];
    assert.equal(patch(before, unifiedDiff(before, after)), after);
  }
  assert.equal(unifiedDiff("a\nb\n", "a\nc\n"), "@@ -1,2 +1,2 @@\n a\n-b\n+c");
  assert.equal(unifiedDiff("same", "same"), "");
});

test("history records, compares and restores exactly the task's files", (t) => {
  const { history, read, write, exists, remove } = setup(t);
  write("Assets/A/one.cs", "1");
  write("Assets/A/one.cs.meta", "m1");
  write("Assets/A/two.cs", "2");
  write("Assets/B/other.cs", "x");
  const resources = ["Assets/A", "Assets/New.mat", "editor"];
  history.begin("t", resources);
  assert.deepEqual(history.changes("t", resources), []);

  write("Assets/A/one.cs", "1!");
  remove("Assets/A/two.cs");
  write("Assets/New.mat", "n");
  write("Assets/New.mat.meta", "mn");
  write("Assets/A/Sub/deep/x.cs", "x");
  write("Assets/B/other.cs", "y");
  assert.deepEqual(history.changes("t", resources), [
    { file: "Assets/A/Sub/deep/x.cs", change: "added" },
    { file: "Assets/A/one.cs", change: "modified" },
    { file: "Assets/A/two.cs", change: "deleted" },
    { file: "Assets/New.mat", change: "added" },
    { file: "Assets/New.mat.meta", change: "added" },
  ]);
  history.end("t", history.stateFor("t", resources));
  assert.deepEqual(history.changedSince("t", resources), []);
  write("Assets/A/one.cs", "1!!");
  assert.deepEqual(history.changedSince("t", resources), ["Assets/A/one.cs"]);

  const kept = history.undo("t", resources);
  assert.deepEqual([read("Assets/A/one.cs"), read("Assets/A/two.cs"), read("Assets/B/other.cs")], ["1", "2", "y"]);
  assert.ok(!exists("Assets/A/Sub"), "folders of the task go too");
  assert.ok(!exists("Assets/New.mat") && !exists("Assets/New.mat.meta"));
  assert.equal(readFileSync(join(kept, "Assets/A/one.cs"), "utf8"), "1!!");
  assert.deepEqual(history.changes("t", resources), []);
});

test("a task taken up again keeps its first record unless others changed the files meanwhile", (t) => {
  const { history, write } = setup(t);
  const resources = ["Assets/A.cs"];
  write("Assets/A.cs", "1");
  history.begin("t", resources);
  write("Assets/A.cs", "2");
  history.end("t", history.stateFor("t", resources));
  history.begin("t", resources);
  assert.equal(history.changes("t", resources).length, 1);
  history.end("t", history.stateFor("t", resources));
  write("Assets/A.cs", "3");
  history.begin("t", resources);
  assert.deepEqual(history.changes("t", resources), []);
});

test("resources that are too large are left alone, with a reason", (t) => {
  const { history, write, project } = setup(t);
  write("Assets/Video/big.mp4", "");
  truncateSync(join(project, "Assets/Video/big.mp4"), 201 * 1024 * 1024);
  history.begin("t", ["Assets/Video"]);
  assert.equal(history.stateFor("t", ["Assets/Video"]), undefined, "does not read it all just to finish");
  assert.equal(history.changes("t", ["Assets/Video"]), null);
  assert.match(history.missing("t"), /201 MB/);
});

test("undoing never silently discards what another task saved in the same scene", async (t) => {
  const project = tempProject(t);
  mkdirSync(join(project, "Assets"));
  const scene = join(project, "Assets", "Main.unity");
  writeFileSync(scene, "base");
  const { call } = await connect(t, project);
  const { agent: a } = await call("team_join", { name: "a" });
  const { agent: b } = await call("team_join", { name: "b" });
  await call("task_plan", {
    tasks: ["Left", "Right"].map((id) => ({ id, title: id, description: id, resources: [`Assets/Main.unity#${id}`] })),
  });
  await call("task_next", { agent: a, task: "Left" });
  await call("task_next", { agent: b, task: "Right" });
  writeFileSync(scene, "base left");
  await assert.rejects(call("task_undo", { agent: a, task: "Left" }), /"Right" \(Assets\/Main.unity\)/);
  writeFileSync(scene, "base left right");
  await call("task_update", { agent: b, task: "Right", status: "done" });
  await call("task_update", { agent: a, task: "Left", status: "done" });
  await assert.rejects(call("task_undo", { agent: a, task: "Left" }), /changed the same files at the same time: "Right"/);
  assert.match(await call("task_changes", { task: "Left" }), /Task "Right" ran at the same time/);
  assert.equal(readFileSync(scene, "utf8"), "base left right");
  await call("task_undo", { agent: a, task: "Left", force: true });
  assert.equal(readFileSync(scene, "utf8"), "base");
});
