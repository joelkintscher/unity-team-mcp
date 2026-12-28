// Runs in a real Unity editor: open a project with the package in Unity, then
//   UNITY_PROJECT_PATH=/path/to/project npm run test:editor
// Everything happens in Assets/UnityTeamTest, which is deleted afterwards. The open scenes must be saved and the board empty.
import assert from "node:assert/strict";
import { cpSync, existsSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { after, before, describe, it as test } from "node:test";
import { fileURLToPath } from "node:url";
import { connect, onEnd } from "./helpers.mjs";

const PROJECT = process.env.UNITY_PROJECT_PATH;
const FIXTURES = join(dirname(fileURLToPath(import.meta.url)), "fixtures");
const ROOT = "Assets/UnityTeamTest";
const SCENE = `${ROOT}/Main.unity`;

const file = (path) => join(PROJECT, path);
const read = (path) => readFileSync(file(path), "utf8");
const write = (path, content) => writeFileSync(file(path), content);
const json = (result) => JSON.parse(result.content[0].text);

describe("the package in a real editor", { skip: PROJECT ? false : "needs UNITY_PROJECT_PATH", concurrency: 1 }, () => {
  const session = {};
  let u;
  let previousScenes;

  before(async () => {
    const cleanups = [];
    session.end = async () => { for (const c of cleanups.reverse()) await c(); };
    const { call, raw } = await connect({ after: (f) => cleanups.push(f) }, PROJECT);
    u = {
      call, raw,
      edit: async (...ops) => (await call("unity_edit", { scene: SCENE, ops })).results,
      assets: async (...ops) => (await call("unity_edit_assets", { ops })).results,
      tree: (args = {}) => call("unity_hierarchy", args),
      inspect: async (path, component) => (await call("unity_inspect", { path, component })).components[0].properties,
      undo: () => call("unity_call", { method: "TeamTestTools.Undo" }),
    };
    const status = await call("unity_status");
    assert.ok(!existsSync(file(ROOT)), `${ROOT} already exists`);
    assert.ok(!status.playing && status.scenes.every((s) => !s.dirty), "Stop playing and save the open scenes first.");
    assert.equal((await call("team_status")).tasks.length, 0, "The project's task board must be empty.");
    previousScenes = status.scenes.map((s) => s.path).filter(Boolean);
    cpSync(FIXTURES, file(ROOT), { recursive: true });
    const compiled = await call("unity_compile");
    assert.deepEqual(compiled, { ok: true, errors: [] });
    await call("unity_open_scene", { scene: SCENE, create: true, replace: true });
  });

  after(async () => {
    try {
      if (!previousScenes) return;
      const dirty = (await u.call("unity_status")).scenes.some((s) => s.dirty);
      if (dirty) await u.edit({ op: "save_scene" });
      for (const [i, scene] of previousScenes.entries()) await u.call("unity_open_scene", { scene, replace: i === 0 });
      await u.call("task_clear", { everything: true });
      rmSync(file(ROOT), { recursive: true, force: true });
      rmSync(file(`${ROOT}.meta`), { force: true });
      await u.call("unity_compile");
    } finally {
      await session.end();
    }
  });

  test("scene edits: create, set, move, undo as one step", async () => {
    assert.deepEqual(
      await u.edit(
        { op: "create", path: "Level" },
        { op: "create", path: "Level/Hero", primitive: "Cube", position: [1, 2, 3], components: { TeamTestHero: { speed: 7, mode: "run" }, BoxCollider: { isTrigger: true } } },
        { op: "create", path: "Level/Spawn" },
        { op: "set", path: "Level/Hero", component: "TeamTestHero", values: { target: { object: "Level/Spawn" }, waypoints: [[0, 0, 0], [1, 1, 1]], tint: "#ff0000", health: 50 } },
      ),
      ["Level", "Level/Hero", "Level/Spawn", "Level/Hero"],
    );
    assert.deepEqual(await u.inspect("Level/Hero", "TeamTestHero"), {
      speed: 7, mode: "Run", tint: [1, 0, 0, 1], waypoints: [[0, 0, 0], [1, 1, 1]],
      target: { object: "Level/Spawn", type: "Transform" }, health: 50, faulty: false,
    });
    assert.equal((await u.inspect("Level/Hero", "BoxCollider")).m_IsTrigger, true);
    const before = await u.tree();
    await u.edit({ op: "move", path: "Level/Hero" }, { op: "rename", path: "Hero", name: "Boss" }, { op: "object", path: "Boss", active: false, layer: "UI" });
    assert.match(await u.tree(), /\nBoss \(inactive\)/);
    await u.undo();
    assert.equal(await u.tree(), before, "one undo takes back the whole call");
    await u.undo();
    assert.doesNotMatch(await u.tree(), /Level/);
  });

  test("a failing edit changes nothing and says what is wrong", async () => {
    await u.edit({ op: "create", path: "A" }, { op: "create", path: "A/B" }, { op: "add_component", path: "A", component: "Rigidbody" });
    const before = await u.tree();
    const fails = (op, message) =>
      assert.rejects(u.edit({ op: "create", path: "New" }, { op: "delete", path: "A/B" }, op), (e) => {
        assert.match(e.message, message);
        assert.match(e.message, /^ops\[2\] \(\w+\): .*All changes of this call were undone\.$/s);
        return true;
      });
    await fails({ op: "delete", path: "Nope" }, /Root objects: .*A, New/);
    await fails({ op: "create", path: "X/Y" }, /no object "X"/);
    await fails({ op: "create", path: "A" }, /already exists/);
    await fails({ op: "add_component", path: "A", component: "Rigidbodie" }, /no component type/);
    await fails({ op: "set", path: "A", component: "Rigidbody", values: { mass: 5, weight: 1 } }, /"weight". Available: m_Mass/);
    await fails({ op: "set", path: "A", component: "Rigidbody", values: { mass: "heavy" } }, /heavy does not fit m_Mass/);
    await fails({ op: "move", path: "A", parent: "A" }, /into itself/);
    await fails({ op: "create", path: "C", prefab: "Assets/None.prefab" }, /no prefab/);
    assert.equal(await u.tree(), before);
    assert.equal((await u.inspect("A", "Rigidbody")).m_Mass, 1);
    await u.edit({ op: "delete", path: "A" }, { op: "save_scene" });
  });

  test("prefabs are edited atomically and do not touch the scene", async () => {
    const prefab = `${ROOT}/Orc.prefab`;
    await u.edit({ op: "create", path: "Orc", components: { TeamTestHero: { speed: 2 } } }, { op: "create", path: "Orc/Hand" }, { op: "save_prefab", path: "Orc", asset: prefab });
    const edit = (...ops) => u.call("unity_edit", { prefab, ops });
    await edit({ op: "set", path: "Orc", component: "TeamTestHero", values: { speed: 9 } }, { op: "create", path: "Orc/Hand/Sword", primitive: "Cube" });
    assert.match(await u.tree({ prefab }), /^Orc: TeamTestHero\n {2}Hand\n {4}Sword: /);
    const saved = read(prefab);
    assert.match(saved, /speed: 9/);
    await assert.rejects(edit({ op: "delete", path: "Orc/Hand" }, { op: "delete", path: "Orc" }), /undone/);
    assert.equal(read(prefab), saved);
    assert.equal((await u.inspect("Orc", "TeamTestHero")).speed, 9, "the instance follows its prefab");
    await u.edit({ op: "delete", path: "Orc" }, { op: "save_scene" });
  });

  test("assets: create, change, and refuse to delete what is used", async () => {
    await u.assets(
      { op: "create_material", asset: `${ROOT}/Stone.mat`, values: { color: "#00ff00", _EmissionColor: [1, 1, 1, 1], _EMISSION: true, renderQueue: 3000 } },
      { op: "create_asset", asset: `${ROOT}/Axe.asset`, type: "TeamTestWeapon", values: { damage: 12, material: { asset: `${ROOT}/Stone.mat` } } },
    );
    const material = await u.call("unity_inspect", { asset: `${ROOT}/Stone.mat` });
    assert.ok(material.keywords.includes("_EMISSION"));
    assert.match(read(`${ROOT}/Axe.asset`), /damage: 12/);
    assert.deepEqual((await u.call("unity_find_assets", { usagesOf: `${ROOT}/Stone.mat` })).usedBy, [`${ROOT}/Axe.asset`]);
    await assert.rejects(u.assets({ op: "delete", asset: `${ROOT}/Stone.mat` }), /still used by .*Axe\.asset/);
    await assert.rejects(u.assets({ op: "set", asset: `${ROOT}/Stone.mat`, values: { _Nope: 1 } }), /no property "_Nope"/);
    await u.assets({ op: "move", asset: `${ROOT}/Stone.mat`, to: `${ROOT}/Rock.mat` }, { op: "delete", asset: `${ROOT}/Axe.asset` }, { op: "delete", asset: `${ROOT}/Rock.mat` });
    assert.ok(!existsSync(file(`${ROOT}/Axe.asset`)) && !existsSync(file(`${ROOT}/Rock.mat`)));
  });

  test("the health check finds what compilers miss", async () => {
    await u.assets({ op: "create_material", asset: `${ROOT}/Gone.mat` });
    await u.edit(
      { op: "create", path: "Broken", primitive: "Cube", components: { TeamTestHero: {}, MeshRenderer: { m_Materials: [{ asset: `${ROOT}/Gone.mat` }] } } },
      { op: "save_scene" },
    );
    await u.assets({ op: "delete", asset: `${ROOT}/Gone.mat`, force: true });
    await u.call("unity_open_scene", { scene: SCENE, replace: true });
    const { ok, problems, unassignedFields } = await u.call("unity_check");
    assert.equal(ok, false);
    assert.match(problems.join("\n"), /#Broken: MeshRenderer has an empty material slot/);
    assert.match(problems.join("\n"), /m_Materials.*refers to something that no longer exists/);
    assert.deepEqual(unassignedFields, [`${SCENE}#Broken: TeamTestHero.target`]);
    await u.edit({ op: "delete", path: "Broken" }, { op: "save_scene" });
  });

  test("screenshots show something", async () => {
    await u.edit({ op: "create", path: "Box", primitive: "Cube", position: [0, 1, 0] });
    for (const args of [{ view: "game" }, { view: "scene" }, { view: "object", path: "Box" }]) {
      const { content } = await u.raw("unity_screenshot", args);
      const image = content.find((c) => c.type === "image");
      assert.ok(image, content[0].text);
      assert.ok(image.data.length > 8000, `${args.view} looks empty (${image.data.length})`);
    }
    await u.edit({ op: "delete", path: "Box" }, { op: "save_scene" });
  });

  test("compile errors are reported, and calls survive the script reload", async () => {
    write(`${ROOT}/Extra.cs`, "class TeamTestExtra { int a = missing; }");
    const broken = await u.call("unity_compile");
    assert.equal(broken.ok, false);
    assert.match(broken.errors.join(), /CS0103/);
    await assert.rejects(u.call("unity_playtest", { steps: [{ do: "wait", seconds: 1 }] }), /do not compile/);
    write(`${ROOT}/Extra.cs`, "class TeamTestExtra { }");
    let busy = true;
    const asking = Array.from({ length: 4 }, async () => {
      let answers = 0;
      for (; busy; answers++) assert.match(await u.tree(), /Main Camera/);
      return answers;
    });
    assert.deepEqual(await u.call("unity_compile"), { ok: true, errors: [] });
    busy = false;
    for (const answers of await Promise.all(asking)) assert.ok(answers > 0);
  });

  test("a playtest plays, checks, measures and restores the scene", async () => {
    await u.edit({ op: "create", path: "Hero", primitive: "Cube", components: { TeamTestHero: { speed: 5.5 } } }, { op: "save_scene" });
    const ready = (await u.call("unity_status")).input.playtestInput !== "unavailable";
    const move = [{ do: "hold", keys: ["d"], seconds: 0.5 }, { do: "assert", object: "Hero", member: "transform.position.x", is: ">", value: 1 }];
    const result = await u.raw("unity_playtest", {
      steps: [
        ...(ready ? move : []),
        { do: "assert", object: "Hero", component: "TeamTestHero", member: "health", is: "==", value: 100 },
        { do: "screenshot", label: "Moved" },
      ],
    });
    const report = json(result);
    assert.equal(report.passed, true, result.content[0].text);
    assert.ok(report.performance.averageFps > 0);
    assert.ok(result.content.some((c) => c.type === "image"));
    const status = await u.call("unity_status");
    assert.equal(status.playing, false);
    assert.equal(status.activeScene, SCENE);
    assert.match(read(SCENE), /speed: 5.5/);
  });

  test("a playtest fails on checks and on console errors", async () => {
    const failed = await u.call("unity_playtest", { steps: [{ do: "assert", object: "Hero", component: "TeamTestHero", member: "health", is: "<", value: 50.5 }] })
      .catch((e) => e); // With a screenshot, the text is still JSON.
    assert.equal(failed.passed, false);
    assert.match(failed.reason, /but health is 100/);
    await u.edit({ op: "set", path: "Hero", component: "TeamTestHero", values: { faulty: true } });
    const broken = await u.call("unity_playtest", { steps: [{ do: "wait", seconds: 3 }] });
    assert.match(broken.reason, /console shows errors/);
    assert.match(broken.console[0].message, /boom 100/);
    await u.edit({ op: "delete", path: "Hero" }, { op: "save_scene" });
  });

  test("the project's tests run in both modes", async () => {
    await u.edit({ op: "create", path: "X" });
    await assert.rejects(u.call("unity_test"), /Unsaved changes/);
    await u.edit({ op: "delete", path: "X" }, { op: "save_scene" });
    const edit = await u.call("unity_test", { tests: ["TeamTestSample.Good", "TeamTestSample.Bad"] });
    assert.deepEqual([edit.passed, edit.counts, edit.failures?.[0].test], [false, { Passed: 1, Failed: 1 }, "TeamTestSample.Bad"], JSON.stringify(edit));
    const play = await u.call("unity_test", { mode: "play", tests: ["TeamTestPlaySample.Later"], timeout: 60 });
    assert.equal(play.passed, true, JSON.stringify(play));
    // The previous scene must be back as soon as the result is there.
    await u.edit({ op: "create", path: "Y" }, { op: "delete", path: "Y" }, { op: "save_scene" });
    assert.match((await u.call("unity_test", { tests: ["TeamTestSample.None"] })).reason, /No test matched/);
  });

  test("project methods can be called", async () => {
    const call = (method, args) => u.call("unity_call", { method, args });
    const baked = await call("TeamTestTools.Bake", [3, [0, 2, 0]]);
    assert.equal(baked.returned, "3x at 2");
    assert.equal(baked.log[0].message, "baking none");
    await assert.rejects(call("TeamTestTools.Fail"), /threw InvalidOperationException: no light/);
    await assert.rejects(call("TeamTestTools.Bake", ["many", [0, 0, 0]]), /many does not fit Int32 times/);
    await assert.rejects(call("UnityEditor.Undo.PerformUndo"), /in the project's scripts/);
  });

  test("a scene changed on disk is loaded again instead of blocking the editor", async () => {
    await u.edit({ op: "create", path: "OnDisk" }, { op: "save_scene" });
    assert.ok((await u.call("unity_status")).scenes.every((s) => !s.dirty), "saved means saved");
    write(SCENE, read(SCENE).replace("m_Name: OnDisk", "m_Name: FromDisk"));
    assert.equal((await u.call("unity_compile", { timeout: 30 })).ok, true);
    assert.match(await u.tree(), /FromDisk/);
    await u.edit({ op: "rename", path: "FromDisk", name: "InUnity" });
    write(SCENE, read(SCENE).replace("m_Name: FromDisk", "m_Name: Again"));
    await assert.rejects(u.call("unity_compile", { timeout: 30 }), /changed on disk and also has unsaved changes/);
    await u.edit({ op: "delete", path: "InUnity" }, { op: "save_scene" });
  });

  test("two agents share a scene, and one task can be undone with the scene open", async (t) => {
    const other = await connect(t, PROJECT);
    const { agent } = await u.call("team_join", { name: "a" });
    const { agent: b } = await other.call("team_join", { name: "b" });
    write(`${ROOT}/Extra.cs`, "class TeamTestExtra { }");
    await u.call("task_plan", {
      agent,
      tasks: [
        { id: "enemies", title: "E", description: "d", resources: [`${SCENE}#Enemies`, `${ROOT}/Extra.cs`] },
        { id: "light", title: "L", description: "d", resources: [`${SCENE}#Lights`], priority: -1 },
      ],
    });
    assert.equal((await u.call("task_next", { agent })).claimed.id, "enemies");
    assert.equal((await other.call("task_next", { agent: b })).claimed.id, "light");
    await assert.rejects(other.call("unity_edit", { agent: b, scene: SCENE, ops: [{ op: "create", path: "Enemies" }] }), /lock/i);
    await other.call("task_update", { agent: b, task: "light", status: "done" });

    write(`${ROOT}/Extra.cs`, "class TeamTestExtra { int hp; }");
    await u.call("unity_compile", { agent });
    await u.call("unity_edit", { agent, scene: SCENE, ops: [{ op: "create", path: "Enemies" }] });
    await assert.rejects(u.call("task_update", { agent, task: "enemies", status: "done" }), /Unsaved changes/);
    await u.call("unity_edit", { agent, scene: SCENE, ops: [{ op: "save_scene" }] });
    await u.call("task_update", { agent, task: "enemies", status: "done" });
    const changes = await u.call("task_changes", { task: "enemies" });
    assert.match(changes, /modified: .*Extra\.cs/);
    assert.match(changes, /\+class TeamTestExtra \{ int hp; \}/);
    const undone = await u.call("task_undo", { agent, task: "enemies" });
    assert.equal(undone.compile.ok, true);
    assert.equal(read(`${ROOT}/Extra.cs`), "class TeamTestExtra { }");
    assert.doesNotMatch(await u.tree(), /Enemies/, "the open scene shows the restored file");
  });
});
