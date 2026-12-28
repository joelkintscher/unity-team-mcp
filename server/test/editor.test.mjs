// Runs in a real Unity editor: open the folder test-project in Unity, then run npm run test:editor.
// To use a copy of another project instead, open it and set UNITY_PROJECT_PATH. Everything happens in Assets/UnityTeamTest,
// which is deleted afterwards. The open scenes must be saved and the task board empty.
import assert from "node:assert/strict";
import { cpSync, existsSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { basename, dirname, join } from "node:path";
import { after, before, describe, it as test } from "node:test";
import { fileURLToPath } from "node:url";
import { examples } from "../dist/examples.js";
import { isOpen } from "../dist/project.js";
import { connect } from "./helpers.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const TEST_PROJECT = join(HERE, "..", "..", "test-project");
const PROJECT = process.env.UNITY_PROJECT_PATH || (isOpen(join(TEST_PROJECT, ".unity-mcp")) ? TEST_PROJECT : undefined);
const isTestProject = PROJECT === TEST_PROJECT;
const FIXTURES = join(HERE, "fixtures");
const ROOT = "Assets/UnityTeamTest";
const SCENE = `${ROOT}/Main.unity`;

const file = (path) => join(PROJECT, path);
const read = (path) => readFileSync(file(path), "utf8");
const write = (path, content) => writeFileSync(file(path), content);
const json = (result) => JSON.parse(result.content[0].text);

describe("the package in a real editor", { skip: PROJECT ? false : "needs test-project to be open in Unity", concurrency: 1 }, () => {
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
    await u.edit({ op: "create", path: "Twin", components: { TeamTestHero: {} } }, { op: "save_scene" });
    assert.deepEqual((await u.call("unity_check")).unassignedFields, [`${SCENE}#Broken: TeamTestHero.target (and 1 more here)`]);
    await u.edit({ op: "delete", path: "Broken" }, { op: "delete", path: "Twin" }, { op: "save_scene" });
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
    assert.deepEqual((await u.call("team_status")).locks, [], "a playtest that cannot start releases the editor");
    assert.match(JSON.stringify(await u.call("unity_console", { level: "error" })), /CS0103/);
    write(`${ROOT}/Extra.cs`, "class TeamTestExtra { }");
    let busy = true;
    const asking = Array.from({ length: 4 }, async () => {
      let answers = 0;
      for (; busy; answers++) assert.match(await u.tree(), /Main Camera/);
      return answers;
    });
    assert.deepEqual(await u.call("unity_compile"), { ok: true, errors: [] });
    busy = false;
    assert.doesNotMatch(JSON.stringify(await u.call("unity_console", { level: "error" })), /CS0103/, "fixed errors are gone");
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

  test("code runs without a file in the project", async () => {
    const run = (code) => u.call("unity_code", { code });
    const result = await run(`using System.Text;
      var names = new StringBuilder();
      foreach (var hero in new[] { "a", "b" }) names.Append(hero);
      Debug.Log("from code");
      return new { names = names.ToString(), type = typeof(TeamTestHero).Name, scene = SceneManager.GetActiveScene().path };`);
    assert.deepEqual(result.returned, { names: "ab", type: "TeamTestHero", scene: SCENE });
    assert.equal(result.log[0].message, "from code");
    assert.equal((await run("new GameObject(\"x\").name = \"FromCode\";")).returned, null);
    assert.match(await u.tree(), /FromCode/);
    await run("Object.DestroyImmediate(GameObject.Find(\"FromCode\"));");
    await assert.rejects(run("var a = 1;\nreturn a + missing;"), /nothing was run:\s+code, line 2: CS0103: .*missing/);
    await assert.rejects(run("int[] none = null;\n\nreturn none.Length;"), /threw NullReferenceException[^]*code:3/);
    assert.equal((await run("return 1 + 1;")).returned, 2);
    await u.edit({ op: "save_scene" });
  });

  test("code can wait, and what it recorded is undone when it fails", async () => {
    const run = (code) => u.call("unity_code", { code });
    const waited = await run(`await System.Threading.Tasks.Task.Delay(300);
      Debug.Log("waited");
      return System.Threading.Thread.CurrentThread.ManagedThreadId;`);
    assert.deepEqual([waited.returned, waited.log[0].message], [1, "waited"], "goes on in the main thread, also in the background");
    await assert.rejects(run("await System.Threading.Tasks.Task.Yield();\nthrow new Exception(\"late\");"), /threw Exception: late[^]*code:2/);
    await assert.rejects(run(`Undo.RegisterCreatedObjectUndo(new GameObject("Half"), "x"); throw new Exception("stop");`), /stop/);
    assert.doesNotMatch(await u.tree(), /Half/);
    await u.edit({ op: "save_scene" });
  });

  test("compile errors of code come with hints", async () => {
    const error = (await u.call("unity_code", { code: "// comment\nusing UnityEngine.AI;\nnew Mesh().Triangles = null;\nnew Regex(\"a\");" }).catch((e) => e)).message;
    assert.match(error, /line 3: CS1061: .*Hint: Mesh has triangles/);
    assert.match(error, /line 4: CS0246: .*Hint: it is in System\.Text\.RegularExpressions/);
  });

  test("the console is still read after the game has ended", async () => {
    await u.call("unity_playtest", { steps: [{ do: "wait", seconds: 0.2 }] });
    const { log } = await u.call("unity_code", { code: "Debug.LogWarning(\"after the game\");" });
    assert.deepEqual(log.map((e) => e.message), ["after the game"]);
  });

  test("code runs in the game, and the profiler names the slow scripts", async () => {
    const steps = [
      { do: "code", code: "var o = new GameObject(\"Slow\", typeof(TeamTestSlow)); await Awaitable.NextFrameAsync(); return o.name;" },
      { do: "wait", seconds: 1 },
      { do: "code", code: "return Time.time > 1000;" },
    ];
    const report = json(await u.raw("unity_playtest", { steps, profile: true }));
    assert.equal(report.passed, false);
    assert.equal(report.reason, "The code returned false.");
    assert.deepEqual(report.steps.map((s) => s.returned), ["Slow", undefined, false]);
    const [slowest] = report.performance.hotspots.scripts;
    assert.equal(slowest.name, "TeamTestSlow.Update()");
    assert.ok(slowest.msPerFrame > 0.5 && slowest.garbageKbPerFrame > 5, JSON.stringify(slowest));
    await assert.rejects(u.call("unity_playtest", { steps: [{ do: "wait", seconds: 1 }, { do: "code", code: "x" }] }), /step 2, line 1/);
    assert.equal((await u.call("unity_status")).playing, false, "code that does not compile does not even start the game");
  });

  // project-settings and build change the project beyond the test folder, so they are only compiled.
  test("the examples work", { skip: isTestProject ? false : "needs the packages of test-project" }, async (t) => {
    const scene = `${ROOT}/Examples.unity`;
    await u.call("unity_open_scene", { scene, create: true, replace: true });
    const run = (code) => u.call("unity_code", { code: code.replaceAll("Assets/Examples", `${ROOT}/Examples`) });
    await run(`Directory.CreateDirectory("Assets/Examples");
      foreach (var name in new[] { "Tree", "Grass" })
      {
          var o = GameObject.CreatePrimitive(PrimitiveType.Quad);
          var material = new Material(o.GetComponent<Renderer>().sharedMaterial.shader) { enableInstancing = true };
          AssetDatabase.CreateAsset(material, $"Assets/Examples/{name}.mat");
          o.GetComponent<Renderer>().sharedMaterial = material;
          Object.DestroyImmediate(o.GetComponent<Collider>());
          PrefabUtility.SaveAsPrefabAsset(o, $"Assets/Examples/{name}.prefab");
          Object.DestroyImmediate(o);
      }`);
    const COMPILED = "compiled";
    const expected = {
      terrain: (r) => r.layers === 2 && r.center > 1,
      "terrain-plants": (r) => r.trees > 100 && r.grass > 1000,
      "place-objects": (r) => r.placed > 10,
      animator: (r) => r.start === "Move" && r.states.length === 2 && r.layers === 2,
      "animation-clip": (r) => r.isLooping && r.curves === 2 && r.events === 1,
      navmesh: (r) => r.path === "PathComplete" && r.corners > 2,
      lighting: (r) => r.probes === 18,
      particles: (r) => r.particleCount > 5,
      ui: (r) => r.listeners === 1,
      tilemap: (r) => r.tiles === 16,
      "prefab-variants": (r) => r.type === "Variant" && r.changes[0] === "BoxCollider" && r.added === 1 && !r.left && r.inherited,
      "input-actions": (r) => r.actions.join() === "Move,Jump" && r.bindings === 8,
      textures: (r) => r.length === 1,
      lod: (r) => r.lodCount === 3,
      "heavy-assets": (r) => r.meshes.length > 3 && r.renderers > 10,
      packages: (r) => r.state === "installed already",
      "project-settings": (r) => r === COMPILED,
      build: (r) => r === COMPILED,
    };
    assert.deepEqual([...examples.keys()].sort(), Object.keys(expected).sort());
    for (const [topic, holds] of Object.entries(expected)) {
      await t.test(topic, async () => {
        const { code: example } = examples.get(topic);
        const compileOnly = topic === "project-settings" || topic === "build";
        const code = compileOnly ? example.replace(/^(?!\/\/|using |\s*$)/m, `if (DateTime.Now.Year > 0) return "${COMPILED}";\n`) : example;
        const { returned, log } = await run(code);
        assert.ok(holds(returned), JSON.stringify(returned));
        assert.deepEqual(log.filter((e) => e.level === "error"), []);
      });
    }
    await u.call("unity_edit", { scene, ops: [{ op: "save_scene" }] });
    await u.call("unity_open_scene", { scene: SCENE, replace: true });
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

  test("locks protect scene branches, prefabs and assets from other agents", async (t) => {
    const other = await connect(t, PROJECT);
    const { agent } = await u.call("team_join", { name: "level" });
    const prefab = `${ROOT}/Locked.prefab`;
    await u.edit(
      { op: "create", path: "Level" }, { op: "create", path: "Level/Tree" }, { op: "create", path: "Player" },
      { op: "create", path: "Locked" }, { op: "create", path: "Locked/Hand" }, { op: "create", path: "Locked/Foot" },
      { op: "save_prefab", path: "Locked", asset: prefab }, { op: "save_scene" },
    );
    const resources = [`${SCENE}#Level`, `${prefab}#Locked/Hand`, `${ROOT}/Art`];
    await u.call("lock", { agent, action: "acquire", resources });
    const before = await u.tree();
    const scene = (op) => other.call("unity_edit", { scene: SCENE, ops: [op] });
    await assert.rejects(scene({ op: "transform", path: "Level/Tree", position: [1, 0, 0] }), /locked by level-/);
    await assert.rejects(scene({ op: "move", path: "Player", parent: "Level" }), /locked/);
    await assert.rejects(scene({ op: "rename", path: "Player", name: "Level" }), /locked/);
    const inPrefab = (path) => other.call("unity_edit", { prefab, ops: [{ op: "delete", path }] });
    await assert.rejects(inPrefab("Locked/Hand"), /locked by level-/);
    await assert.rejects(
      other.call("unity_edit_assets", { ops: [{ op: "create_material", asset: `${ROOT}/Art/New.mat` }] }), /locked by level-/);
    assert.equal(await u.tree(), before);
    await inPrefab("Locked/Foot");
    assert.doesNotMatch(await u.tree({ prefab }), /Foot/);
    await scene({ op: "delete", path: "Player" });
    await u.call("lock", { agent, action: "release", resources });
    await u.edit({ op: "delete", path: "Level" }, { op: "delete", path: "Locked" }, { op: "save_scene" });
  });

  test("a playtest keeps others out, opens the gate and shows up on the dashboard", async (t) => {
    const other = await connect(t, PROJECT);
    const { agent } = await u.call("team_join", { name: "qa" });
    await u.call("task_plan", { tasks: [{ id: "jump", title: "Jump", description: "d", requiresPlaytest: true }] });
    await u.call("task_next", { agent });
    const finish = () => u.call("task_update", { agent, task: "jump", status: "done" });
    await assert.rejects(finish(), /passing playtest/);
    const { url } = await other.call("dashboard");
    const running = u.raw("unity_playtest", { agent, steps: [{ do: "wait", seconds: 2 }, { do: "screenshot", label: "End" }] });
    await new Promise((r) => setTimeout(r, 700));
    await assert.rejects(other.call("unity_edit", { scene: SCENE, ops: [{ op: "create", path: "X" }] }), /"editor" is locked by qa-/);
    const report = json(await running);
    assert.equal(report.passed, true);
    await finish();
    const state = await (await fetch(`${url}api/state`)).json();
    assert.equal(state.unity.connected, true);
    const shown = state.playtests.find((p) => p.id === report.id);
    assert.equal(shown.report.passed, true);
    const picture = await fetch(`${url}playtests/${report.id}/0.jpg`);
    assert.ok(picture.ok && (await picture.arrayBuffer()).byteLength > 1000);
    await u.call("task_clear", { everything: true });
  });

  test("a dialog is reported at once instead of blocking the agents", { skip: process.platform !== "win32" }, async () => {
    const asking = u.call("unity_call", { method: "TeamTestTools.Ask", args: [9] }).catch((e) => e);
    await new Promise((r) => setTimeout(r, 500));
    const started = Date.now();
    await assert.rejects(
      u.call("unity_edit", { scene: SCENE, ops: [{ op: "create", path: "Late" }] }), /dialog: Team test - Really\? \[Yes\] \[No\]\. Nothing was done/);
    assert.ok(Date.now() - started < 6000, `took ${Date.now() - started} ms`);
    assert.match((await asking).message, /dialog: Team test.*already started/);
    let status;
    for (let i = 0; i < 40 && !status; i++) status = await u.call("unity_status").catch(() => new Promise((r) => setTimeout(r, 300)));
    assert.ok(status, "works again after the answer");
    assert.doesNotMatch(await u.tree(), /Late/, "what was given up does not happen later");
  });

  test("a server that was not started in a project finds the open one", async (t) => {
    const { call } = await connect(t, undefined, tmpdir());
    const found = await call("unity_status").catch((e) => e);
    if (found instanceof Error) assert.match(found.message, /Several projects are open.*UNITY_PROJECT_PATH/);
    else assert.equal(found.project, basename(PROJECT));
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
