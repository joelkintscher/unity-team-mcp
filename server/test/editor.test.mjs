// Runs the real Unity plugin inside a small stand-in for the editor (see fake-editor/) and talks to it through the real server.
import assert from "node:assert/strict";
import { execFileSync, spawn, spawnSync } from "node:child_process";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { createInterface } from "node:readline";
import { availableParallelism } from "node:os";
import { before, describe, it as test } from "node:test";
import { fileURLToPath } from "node:url";
import { connect, tempProject } from "./helpers.mjs";

const HOST = join(dirname(fileURLToPath(import.meta.url)), "..", "..", "fake-editor", "Host");
const skip = spawnSync("dotnet", ["--version"]).status === 0 ? false : "needs the .NET SDK";

before(() => {
  if (!skip) execFileSync("dotnet", ["build", "--nologo", "-v", "q", HOST], { stdio: "pipe" });
});

/** A project with an open editor and one connected agent session. */
async function open(t, files = {}) {
  const project = tempProject(t);
  const write = (path, content) => {
    mkdirSync(dirname(join(project, path)), { recursive: true });
    writeFileSync(join(project, path), content);
  };
  write("Assets/Scripts/Player.cs", "class Player {}");
  for (const [path, content] of Object.entries(files)) write(path, content);
  const editor = spawn("dotnet", [join(HOST, "bin", "Debug", "net8.0", "Host.dll"), project], {
    stdio: ["pipe", "pipe", "inherit"],
    env: { ...process.env, LANG: "de_DE.UTF-8", LC_ALL: "de_DE.UTF-8" }, // Writes 1,5 for 1.5 where the code is careless.
  });
  t.after(() => editor.kill());
  const output = createInterface({ input: editor.stdout })[Symbol.asyncIterator]();
  const line = async () => (await output.next()).value;
  assert.equal(await line(), "ready");
  const { call, raw } = await connect(t, project);
  return {
    project, call, raw, write,
    read: (path) => readFileSync(join(project, path), "utf8"),
    exists: (path) => existsSync(join(project, path)),
    /** Something the user does in the editor. */
    user: (command) => (editor.stdin.write(`${command}\n`), line()),
    edit: async (...ops) => (await call("unity_edit", { ops })).results,
    tree: (args = {}) => call("unity_hierarchy", args),
    inspect: async (path, component) => (await call("unity_inspect", { path, component })).components[0],
  };
}

// Each test has its own editor and server process.
describe("the plugin in an editor", { skip, concurrency: Math.min(4, availableParallelism()) }, () => {
  test("scene edits: create, set, move, undo as one step", async (t) => {
    const u = await open(t);
    assert.deepEqual(
      await u.edit(
        { op: "create", path: "Level" },
        { op: "create", path: "Level/Hero", primitive: "Cube", position: [1, 2, 3], components: { Player: { speed: 7, mode: "run" }, BoxCollider: { isTrigger: true } } },
        { op: "create", path: "Level/Spawn" },
        {
          op: "set", path: "Level/Hero", component: "Player",
          values: {
            weapon: { object: "Level/Spawn" }, waypoints: [[0, 0, 0], [1, 1, 1]], tint: "#ff0000", ground: ["UI", "Enemy"],
            "own.armor": 9, stats: [{ armor: 3, bonus: [1.5] }], title: "Orc",
          },
        },
      ),
      ["Level", "Level/Hero", "Level/Spawn", "Level/Hero"],
    );
    const { properties } = await u.inspect("Level/Hero", "Player");
    assert.deepEqual(properties, {
      speed: 7, health: 100, mode: "Run", ground: (1 << 5) | (1 << 6), tint: [1, 0, 0, 1], title: "Orc",
      waypoints: [[0, 0, 0], [1, 1, 1]], stats: [{ armor: 3, bonus: [1.5] }], own: { armor: 9, bonus: [] },
      weapon: { object: "Level/Spawn", type: "GameObject" }, body: null,
    });
    assert.equal((await u.inspect("Level/Hero", "BoxCollider")).properties.m_IsTrigger, true);
    assert.deepEqual((await u.inspect("Level/Hero", "Transform")).position, [1, 2, 3]);

    await u.edit({ op: "move", path: "Level/Hero" }, { op: "rename", path: "Hero", name: "Boss" }, { op: "object", path: "Boss", active: false, tag: "Enemy", layer: "Enemy" });
    assert.match(await u.tree(), /^# \(unsaved scene\) \(unsaved changes\)\n[^]*\nLevel\n  Spawn\nBoss \(inactive\): MeshRenderer, BoxCollider, Player\n$/);
    await u.user("undo");
    assert.match(await u.tree(), /\nLevel\n  Hero: [^\n]*\n  Spawn\n$/, "one undo takes back the whole call, including the position among siblings");
    await u.user("undo");
    assert.doesNotMatch(await u.tree(), /Level/);
  });

  test("a failing edit changes nothing and says what is wrong", async (t) => {
    const u = await open(t);
    await u.edit({ op: "create", path: "A" }, { op: "create", path: "A/B" }, { op: "add_component", path: "A", component: "Jumper" });
    const before = await u.tree();
    const steps = await u.user("undo-steps");
    const fails = (op, message) =>
      assert.rejects(u.edit({ op: "create", path: "New" }, { op: "delete", path: "A/B" }, op), (e) => {
        assert.match(e.message, message);
        assert.match(e.message, /^ops\[2\] \(\w+\): .*All changes of this call were undone\.$/s);
        return true;
      });
    await fails({ op: "delete", path: "Nope" }, /Root objects: Main Camera, Directional Light, A, New/);
    await fails({ op: "delete", path: "A/C" }, /Children of its parent: none/);
    await fails({ op: "create", path: "X/Y" }, /no object "X"/);
    await fails({ op: "create", path: "A" }, /already exists/);
    await fails({ op: "add_component", path: "A", component: "Plaier" }, /no component type "Plaier"/);
    await fails({ op: "remove_component", path: "A", component: "Rigidbody" }, /still requires it/);
    await fails({ op: "add_component", path: "Main Camera", component: "Camera" }, /did not allow adding/);
    await fails({ op: "set", path: "A", component: "Rigidbody", values: { mass: 5, weight: 1 } }, /"weight". Available: m_Mass, m_UseGravity/);
    await fails({ op: "set", path: "A", component: "Rigidbody", values: { mass: "heavy" } }, /heavy does not fit m_Mass \(float\)/);
    await fails({ op: "move", path: "A", parent: "A" }, /into itself/);
    await fails({ op: "object", path: "A", tag: "Nope" }, /no tag/);
    await fails({ op: "create", path: "C", prefab: "Assets/None.prefab" }, /no prefab/);
    assert.equal(await u.tree(), before);
    assert.equal((await u.inspect("A", "Rigidbody")).properties.m_Mass, 1);
    assert.equal(await u.user("undo-steps"), steps);
    await assert.rejects(u.edit({ op: "save_scene", asset: "Assets/S.unity" }, { op: "delete", path: "A" }), /must come last/);
    assert.ok(!u.exists("Assets/S.unity"));
  });

  test("paths tell equal names apart and survive slashes", async (t) => {
    const u = await open(t);
    await u.edit({ op: "create", path: "P" }, { op: "create", path: "P/a" }, { op: "create", path: "P/b" }, { op: "create", path: "P/c" });
    await u.edit({ op: "rename", path: "P/b", name: "a" }, { op: "rename", path: "P/c", name: "x/y" });
    await u.edit({ op: "create", path: "P/a[1]/deep", components: { Player: {} } }, { op: "create", path: "P/x/y/z" });
    assert.match(await u.tree({ path: "P" }), /^P\n  a\n  a\[1\]\n    deep: Player\n  x\/y\n    z\n$/);
    assert.equal(await u.tree({ component: "MonoBehaviour" }), "# (unsaved scene) (unsaved changes)\nP/a[1]/deep: Player\n");
    assert.match(await u.tree({ name: "DEE" }), /\nP\/a\[1\]\/deep: Player\n$/);
    assert.match(await u.tree({ depth: 1 }), /\nP \(\+3 children\)\n/);
    assert.equal((await u.call("unity_inspect", { path: "P/x/y/z" })).path, "P/x/y/z");
  });

  test("prefabs are edited atomically without leaving undo steps", async (t) => {
    const u = await open(t);
    await u.edit({ op: "create", path: "Orc", components: { Player: { speed: 2 } } }, { op: "create", path: "Orc/Hand" }, { op: "save_prefab", path: "Orc", asset: "Assets/Prefabs/Orc.prefab" });
    const steps = await u.user("undo-steps");
    const prefab = "Assets/Prefabs/Orc.prefab";
    const edit = (...ops) => u.call("unity_edit", { prefab, ops });
    await edit({ op: "set", path: "Orc", component: "Player", values: { speed: 9 } }, { op: "create", path: "Orc/Hand/Sword", primitive: "Cube" });
    assert.equal(await u.tree({ prefab }), "Orc: Player\n  Hand\n    Sword: MeshRenderer, BoxCollider\n");
    assert.equal((await u.call("unity_inspect", { prefab, path: "Orc", component: "Player" })).components[0].properties.speed, 9);
    const saved = u.read(prefab);
    await assert.rejects(edit({ op: "delete", path: "Orc/Hand" }, { op: "delete", path: "Orc" }), /root object of a prefab lives and is named as its file.*undone/);
    await assert.rejects(edit({ op: "create", path: "Other" }), /must be below "Orc"/);
    await assert.rejects(edit({ op: "move", path: "Orc/Hand" }), /must be below "Orc"/);
    await assert.rejects(edit({ op: "save_scene" }), /saved automatically/);
    assert.equal(u.read(prefab), saved);
    assert.equal(await u.user("undo-steps"), steps);
    assert.doesNotMatch(await u.tree(), /Sword/, "the open scene is not touched");
    await u.edit({ op: "create", path: "Copy", prefab, position: [0, 5, 0] });
    assert.equal((await u.call("unity_inspect", { path: "Copy", component: "Player" })).prefab, prefab);
  });

  test("assets: create, change, find, and refuse to delete what is used", async (t) => {
    const u = await open(t, { "Assets/Art/stone.png": "png" });
    const assets = (...ops) => u.call("unity_edit_assets", { ops });
    await assets(
      { op: "create_material", asset: "Assets/Art/New/Stone.mat", values: { color: "#00ff00", mainTexture: { asset: "Assets/Art/stone.png" }, _Metallic: 0.5, _EMISSION: true, renderQueue: 3000 } },
      { op: "set", asset: "Assets/Art/stone.png", importer: true, values: { textureType: "Sprite", maxTextureSize: 512 } },
      { op: "create_asset", asset: "Assets/Data/Axe.asset", type: "WeaponData", values: { damage: 12, icon: { asset: "Assets/Art/stone.png" } } },
    );
    const material = await u.call("unity_inspect", { asset: "Assets/Art/New/Stone.mat" });
    assert.deepEqual(material.properties, { _Color: [0, 1, 0, 1], _MainTex: { asset: "Assets/Art/stone.png" }, _Metallic: 0.5, _Tiling: [1, 1, 0, 0], _Mode: 0 });
    assert.deepEqual(material.keywords, ["_EMISSION"]);
    assert.deepEqual((await u.call("unity_inspect", { asset: "Assets/Art/stone.png", importer: true })).properties, { m_MaxTextureSize: 512, m_TextureType: 8 });
    assert.equal((await u.call("unity_inspect", { asset: "Assets/Data/Axe.asset" })).properties.damage, 12);

    await u.edit({ op: "create", path: "Box", primitive: "Cube", components: { MeshRenderer: { m_Materials: [{ asset: "Assets/Art/New/Stone.mat" }] } } }, { op: "save_scene", asset: "Assets/Scenes/Main.unity" });
    const usages = await u.call("unity_find_assets", { usagesOf: "Assets/Art/stone.png" });
    assert.deepEqual(usages.usedBy.sort(), ["Assets/Art/New/Stone.mat", "Assets/Data/Axe.asset"]);
    assert.deepEqual((await u.call("unity_find_assets", { usagesOf: "Assets/Art/New/Stone.mat" })).usedBy, ["Assets/Scenes/Main.unity"]);
    assert.deepEqual((await u.call("unity_find_assets", { search: "t:Material" })).assets, ["Assets/Art/New/Stone.mat (Material)"]);

    await assert.rejects(assets({ op: "delete", asset: "Assets/Art" }), /Assets\/Art is still used by Assets\/Data\/Axe.asset, Assets\/Scenes\/Main.unity/);
    await assert.rejects(assets({ op: "delete", asset: "Assets/Scenes" }), /Main.unity is open/);
    await assert.rejects(assets({ op: "create_material", asset: "Assets/Art/New/Stone.mat" }), /already exists/);
    await assert.rejects(assets({ op: "set", asset: "Assets/Art/New/Stone.mat", values: { _Nope: 1 } }), /no property "_Nope"/);
    await assert.rejects(assets({ op: "set", asset: "Assets/Art/stone.png", importer: true, values: { textureType: "Banana" } }), /It takes: Default, NormalMap, GUI, Sprite/);
    await assert.rejects(assets({ op: "copy", asset: "Assets/Data/Axe.asset", to: "Assets/Data/Axe2.asset" }, { op: "delete", asset: "Assets/Nope.mat" }), /ops\[1\] .*The 1 operation\(s\) before it took effect/);
    await assets({ op: "move", asset: "Assets/Art/New", to: "Assets/Art/Old" }, { op: "delete", asset: "Assets/Data/Axe.asset" }, { op: "delete", asset: "Assets/Data/Axe2.asset" });
    assert.deepEqual((await u.call("unity_find_assets", { usagesOf: "Assets/Art/stone.png" })).usedBy, ["Assets/Art/Old/Stone.mat"], "the index follows changes");
    assert.ok(!u.exists("Assets/Data/Axe.asset"));
  });

  test("the health check finds what compilers miss", async (t) => {
    const u = await open(t);
    await u.edit({ op: "save_scene", asset: "Assets/Main.unity" });
    assert.deepEqual((await u.call("unity_check")).problems, []);
    await u.call("unity_edit_assets", { ops: [{ op: "create_material", asset: "Assets/Gone.mat" }] });
    await u.edit(
      { op: "create", path: "Hero", primitive: "Cube", components: { Player: {}, MeshRenderer: { m_Materials: [{ asset: "Assets/Gone.mat" }] } } },
      { op: "create", path: "Ear", components: { AudioListener: {} } },
      { op: "create", path: "Canvas", components: { GraphicRaycaster: {} } },
      { op: "save_prefab", path: "Hero", asset: "Assets/Hero.prefab" },
    );
    // As if someone removed the script and the material by hand.
    u.write("Assets/Hero.prefab", u.read("Assets/Hero.prefab").replace('"type": "Player"', '"type": "Removed"'));
    await u.edit({ op: "create", path: "Second", prefab: "Assets/Hero.prefab" }, { op: "save_scene" });
    await u.call("unity_edit_assets", { ops: [{ op: "delete", asset: "Assets/Gone.mat", force: true }] });
    await u.call("unity_open_scene", { scene: "Assets/Main.unity", replace: true });
    const report = await u.call("unity_check", { prefabs: true });
    assert.equal(report.ok, false);
    assert.equal(report.prefabsChecked, 1);
    const found = report.problems.join("\n");
    assert.match(found, /Assets\/Main.unity#Second: missing script/);
    assert.match(found, /Assets\/Hero.prefab#Hero: missing script/);
    assert.match(found, /Assets\/Main.unity#Hero: MeshRenderer has an empty material slot/);
    assert.match(found, /MeshRenderer.m_Materials.Array.data\[0\] refers to something that no longer exists/);
    assert.match(found, /2 active audio listeners/);
    assert.match(found, /no EventSystem/);
    assert.deepEqual(report.unassignedFields, ["Assets/Main.unity#Hero: Player.weapon", "Assets/Main.unity#Hero: Player.body"]);
  });

  test("compiling reloads the plugin without losing the connection", async (t) => {
    const u = await open(t);
    u.write("Assets/Scripts/Player.cs", "#error CS0103: The name 'x' does not exist");
    assert.deepEqual(await u.call("unity_compile"), { ok: false, errors: ["CS0103: The name 'x' does not exist"] });
    await assert.rejects(u.call("unity_playtest", { steps: [{ do: "wait", seconds: 1 }] }), /do not compile/);
    const loads = Number(await u.user("loads"));
    u.write("Assets/Scripts/Player.cs", "class Player { int fixed_; }");
    assert.deepEqual(await u.call("unity_compile"), { ok: true, errors: [] });
    assert.equal(Number(await u.user("loads")), loads + 1);
    assert.deepEqual(await u.call("unity_compile"), { ok: true, errors: [] }, "nothing to do is fine too");
    assert.match(await u.tree(), /Main Camera: Camera, AudioListener/);
  });

  test("agents that keep asking do not notice a script reload", async (t) => {
    const u = await open(t);
    const loads = Number(await u.user("loads"));
    let busy = true;
    const ask = async () => {
      let answers = 0;
      for (; busy; answers++) assert.match(await u.tree(), /Main Camera/);
      return answers;
    };
    const agents = Array.from({ length: 8 }, ask);
    for (let i = 0; i < 4; i++) {
      u.write("Assets/Scripts/Player.cs", `class Player { int v${i}; }`);
      assert.equal((await u.call("unity_compile")).ok, true);
    }
    busy = false;
    for (const answers of await Promise.all(agents)) assert.ok(answers > 5, `only ${answers} answers`);
    assert.equal(Number(await u.user("loads")), loads + 4);
  });

  test("a playtest plays, checks, measures and restores the scene", async (t) => {
    const u = await open(t);
    await u.edit({ op: "create", path: "Hero", components: { Player: { speed: 5.5 } } });
    const { content } = await u.raw("unity_playtest", {
      steps: [
        { do: "hold", keys: ["d"], seconds: 0.1 },
        { do: "assert", object: "Hero", member: "transform.localPosition.x", is: ">", value: 1 },
        { do: "assert", object: "Hero", component: "Player", member: "health", is: "==", value: 100 },
        { do: "assert", object: "Hero", component: "Player", member: "speed", is: "==", value: 5.5 },
        { do: "assert", object: "Hero", component: "Player", member: "speed", is: "contains", value: "5.5" },
        { do: "screenshot", label: "Moved" },
        { do: "click_ui", object: "Hero" },
        { do: "wait_until", object: "Clicked", is: "exists", timeout: 2 },
        { do: "monkey", keys: ["d", "k"], seconds: 0.2, seed: 3 },
      ],
    });
    const report = JSON.parse(content[0].text);
    assert.equal(report.passed, true, content[0].text);
    assert.equal(report.steps.length, 9);
    assert.ok(report.steps.every((s) => s.ok));
    assert.equal(report.performance.garbageKbPerFrame, 2);
    assert.ok(report.performance.averageFps > 0);
    assert.deepEqual(content.slice(1).map((c) => c.type), ["text", "image"]);
    assert.match(await u.tree(), /\nHero: Player\n/);
    assert.deepEqual((await u.inspect("Hero", "Transform")).position, [0, 0, 0], "play mode changes are gone");
  });

  test("a playtest fails on checks and on errors from the first frame", async (t) => {
    const u = await open(t);
    await u.edit({ op: "create", path: "Hero", components: { Player: {} } });
    const play = (args) => u.call("unity_playtest", args);
    const failed = await play({ steps: [{ do: "wait", seconds: 0.05 }, { do: "assert", object: "Hero", component: "Player", member: "health", is: "<", value: 50.5 }, { do: "wait", seconds: 9 }] });
    assert.equal(failed.passed, false);
    assert.match(failed.reason, /Expected Hero Player health < 50\.5, but health is 100/);
    assert.deepEqual(failed.steps.map((s) => s.ok), [true, false]);
    await u.edit({ op: "create", path: "Bad", components: { Faulty: {} } });
    const broken = await play({ steps: [{ do: "wait", seconds: 5 }] });
    assert.match(broken.reason, /console shows errors/);
    assert.match(broken.console[0].message, /boom/);
    assert.equal((await play({ steps: [{ do: "wait", seconds: 0.05 }], allowErrors: true })).passed, true);
    assert.match((await play({ steps: [{ do: "wait", seconds: 60 }], allowErrors: true, timeout: 5 })).reason, /Timed out in step 1/);
    assert.equal((await u.call("unity_status")).playing, false);
  });

  test("the project's tests run in both modes", async (t) => {
    const u = await open(t);
    await assert.rejects(u.edit({ op: "create", path: "X" }).then(() => u.call("unity_test")), /Unsaved changes in \(unsaved scene\)/);
    await u.edit({ op: "save_scene", asset: "Assets/Main.unity" });
    const edit = await u.call("unity_test", { tests: ["Good", "Bad.One"] });
    assert.deepEqual([edit.passed, edit.counts, edit.failures[0].test], [false, { Passed: 1, Failed: 1 }, "Bad.One"]);
    assert.equal((await u.call("unity_test", { mode: "play", tests: ["Good"] })).passed, true, "survives the script reload");
    assert.match((await u.call("unity_test", { tests: ["None"] })).reason, /No test matched/);
    assert.match((await u.call("unity_test", { tests: ["Hang"], timeout: 5 })).reason, /Timed out/);
    assert.deepEqual((await u.call("team_status")).locks, []);
  });

  test("project methods can be called", async (t) => {
    const u = await open(t);
    const call = (method, args) => u.call("unity_call", { method, args });
    assert.equal(await u.user("culture"), "1,5", "the editor really runs in German");
    const baked = await call("Tools.Baker.Bake", [3, [0, 2, 0]]);
    assert.equal(baked.returned, "3x at 2");
    assert.equal(baked.log[0].message, "baking none");
    await assert.rejects(call("Tools.Baker.Fail"), /threw InvalidOperationException: no light\n.*Baker\.Fail/s);
    await assert.rejects(call("Tools.Baker.Bake", ["many", [0, 0, 0]]), /many does not fit Int32 times/);
    await assert.rejects(call("Tools.Baker.Bake", []), /takes \(Int32 times, Vector3 at, String label\)/);
    await assert.rejects(call("Tools.Baker.Nope"), /no static method/);
    await assert.rejects(call("UnityEditor.Undo.PerformUndo"), /no type "UnityEditor.Undo" in the project's scripts/);
  });

  test("a task's changes can be reviewed and undone while the editor is open", async (t) => {
    const u = await open(t);
    await u.edit({ op: "create", path: "Level" }, { op: "save_scene", asset: "Assets/Main.unity" });
    const { agent } = await u.call("team_join", { name: "a" });
    await u.call("task_plan", {
      tasks: [
        { id: "enemies", title: "E", description: "d", resources: ["Assets/Main.unity#Enemies", "Assets/Scripts/Enemy", "Assets/Scripts/Player.cs"] },
        { id: "later", title: "L", description: "d", dependsOn: ["enemies"] },
      ],
    });
    await u.call("task_next", { agent });
    u.write("Assets/Scripts/Enemy/Orc.cs", "class Orc {}\n");
    u.write("Assets/Scripts/Player.cs", "class Player { int hp; }");
    await u.call("unity_compile", { agent });
    await u.call("unity_edit", { agent, ops: [{ op: "create", path: "Enemies" }] });
    await assert.rejects(u.call("task_update", { agent, task: "enemies", status: "done" }), /Unsaved changes in Assets\/Main.unity/);
    await assert.rejects(u.call("task_undo", { agent, task: "enemies" }), /Unsaved changes in Assets\/Main.unity/);
    await u.call("unity_edit", { agent, ops: [{ op: "save_scene" }] });
    await u.call("task_update", { agent, task: "enemies", status: "done", result: "Orc exists" });
    const changes = await u.call("task_changes", { task: "enemies" });
    assert.match(changes, /modified: Assets\/Main.unity\nadded: Assets\/Scripts\/Enemy\/Orc.cs\nmodified: Assets\/Scripts\/Player.cs/);
    assert.match(changes, /-class Player \{\}\n\+class Player \{ int hp; \}/);

    const next = await u.call("task_next", { agent });
    assert.deepEqual(next.handoffs, [{ task: "enemies", title: "E", result: "Orc exists", files: ["Assets/Main.unity", "Assets/Scripts/Enemy/Orc.cs", "Assets/Scripts/Player.cs"] }]);
    await assert.rejects(u.call("task_undo", { agent, task: "enemies" }), /Other tasks build on "enemies": later/);
    await u.call("task_update", { agent, task: "later", status: "open" });

    u.write("Assets/Scripts/Player.cs", "class Player { int mine; }");
    await assert.rejects(u.call("task_undo", { agent, task: "enemies" }), /Changed after the task ended: Assets\/Scripts\/Player.cs/);
    u.write("Assets/Scripts/Player.cs", "class Player { int hp; }");
    const undone = await u.call("task_undo", { agent, task: "enemies" });
    assert.equal(undone.compile.ok, true);
    assert.equal(u.read("Assets/Scripts/Player.cs"), "class Player {}");
    assert.ok(!u.exists("Assets/Scripts/Enemy") && !u.exists("Assets/Scripts/Enemy.meta"));
    assert.doesNotMatch(await u.tree(), /Enemies/, "the open scene shows the restored file");
    assert.equal(await u.user("dialogs"), "", "Unity had nothing to ask");
    assert.match(readFileSync(join(undone.keptIn, "Assets/Scripts/Enemy/Orc.cs"), "utf8"), /Orc/);
    assert.equal((await u.call("task_next", { agent })).claimed.id, "enemies");
  });
});
