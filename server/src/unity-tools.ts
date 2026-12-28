import { randomBytes } from "node:crypto";
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { z } from "zod";
import { agentOptional, ctx, progress, text, withImages, type Extra, type Image, type Server } from "./context.js";
import { examples } from "./examples.js";
import { EDITOR, sceneObject } from "./resources.js";
import { assetOp, editOp, playStep, type AssetOp, type EditOp } from "./schemas.js";

interface EditorStatus {
  playing: boolean;
  busy: boolean;
  refreshId: string;
  compileErrors: string[];
  compileFailed: boolean;
  activeScene: string;
  scenes: { path: string; dirty: boolean }[];
}

interface RunStatus<Report> {
  state: "running" | "finished" | "unknown";
  report?: Report;
}

const read = <T>(command: string, params: object = {}, timeoutMs?: number) =>
  ctx().unity.call<T>(command, params, { readOnly: true, timeoutMs });

/** Unity can lose a request while it reloads scripts. Asking again costs nothing, so do not wait long for the answer. */
const POLL_MS = 5_000;

export const readStatus = () => read<EditorStatus>("status", {}, POLL_MS);

/** Imports changed files, compiles, and waits until Unity is idle again. */
export async function compile(agent: string, timeoutSeconds: number, extra?: Extra) {
  const { board, unity } = ctx();
  const id = randomBytes(4).toString("hex");
  await unity.call("refresh", { id });
  const start = Date.now();
  // Unity may report "idle" for a moment between importing, compiling and reloading.
  for (let idle = 0, tick = 1; Date.now() - start < timeoutSeconds * 1000; tick++) {
    await sleep(300);
    const s = await readStatus();
    idle = s.refreshId === id && !s.busy ? idle + 1 : 0;
    if (tick % 15 === 0 && extra) await progress(extra, (Date.now() - start) / 1000);
    if (idle < 2) continue;
    board.heartbeat(agent);
    return { ok: !s.compileFailed && !s.compileErrors.length, errors: s.compileErrors };
  }
  throw new Error(`Unity was still busy after ${timeoutSeconds}s. Check unity_status.`);
}

/** Runs something that needs the editor for itself: starts it, waits for its report, and cleans up on failure. */
async function runExclusively<Report>(
  what: { start: string; status: string; stop: string; name: string },
  agent: string,
  params: { timeout: number },
  graceSeconds: number,
  extra: Extra,
): Promise<{ id: string; report: Report }> {
  const { board, unity } = ctx();
  const id = `${Date.now().toString(36)}-${randomBytes(2).toString("hex")}`;
  board.lock(agent, [EDITOR]);
  try {
    await unity.call(what.start, { id, ...params });
    const start = Date.now();
    for (let tick = 1; ; tick++) {
      await sleep(500);
      const s = await read<RunStatus<Report>>(what.status, { id }, POLL_MS);
      if (s.state === "finished") return { id, report: s.report! };
      if (s.state === "unknown") throw new Error(`Unity lost track of the ${what.name}. Was the editor restarted?`);
      if (Date.now() - start > (params.timeout + graceSeconds) * 1000) throw new Error(`The ${what.name} did not finish in time.`);
      if (extra.signal.aborted) throw new Error("Cancelled.");
      if (tick % 10 === 0) {
        board.heartbeat(agent);
        await progress(extra, (Date.now() - start) / 1000);
      }
    }
  } catch (e) {
    // Do not leave the editor busy for the other agents. The original error matters more than this one.
    await unity.call(what.stop, { id }).catch(() => {});
    throw e;
  } finally {
    board.unlock(agent, [EDITOR]);
  }
}

/** What an operation writes to, as lockable resources. Container is a scene or a prefab. */
function touched(op: EditOp, container: string): string[] {
  const parentOf = (path: string) => path.split("/").slice(0, -1);
  switch (op.op) {
    case "save_scene":
      return op.asset ? [op.asset] : [];
    case "save_prefab":
      return [sceneObject(container, op.path), op.asset];
    case "rename":
      return [sceneObject(container, op.path), sceneObject(container, [...parentOf(op.path), op.name].join("/"))];
    case "move": {
      const name = op.path.split("/").at(-1)!;
      return [sceneObject(container, op.path), sceneObject(container, op.parent ? `${op.parent}/${name}` : name)];
    }
    default:
      return [sceneObject(container, op.path)];
  }
}

const assetsTouched = (op: AssetOp): string[] => ("to" in op ? (op.op === "copy" ? [op.to] : [op.asset, op.to]) : [op.asset]);

const prefabParam = z.string().optional().describe("Look inside this prefab asset instead of the open scenes");

export function registerUnityTools(server: Server) {
  // ---- Look ----

  server.registerTool(
    "unity_status",
    {
      description:
        "Editor state: play mode, open scenes, compile errors, Unity version, and which input system the project uses " +
        "(input.playtestInput says whether unity_playtest can simulate keys and mouse).",
      annotations: { readOnlyHint: true },
    },
    async () => text(await readStatus()),
  );

  server.registerTool(
    "unity_console",
    {
      description: "Read the Unity console, newest last. Repeated messages are merged.",
      inputSchema: {
        level: z.enum(["error", "warning", "log"]).default("warning").describe("Minimum severity"),
        since: z.number().int().optional().describe('Only entries after this "seq"'),
        limit: z.number().int().min(1).max(200).default(30),
      },
      annotations: { readOnlyHint: true },
    },
    async (a) => text(await read("console", a)),
  );

  server.registerTool(
    "unity_hierarchy",
    {
      description:
        'List objects of the open scenes or of a prefab as an indented tree, "Name: components". An object\'s path is the names ' +
        "above it joined with /.",
      inputSchema: {
        path: z.string().optional().describe("Start below this object"),
        prefab: prefabParam,
        depth: z.number().int().min(1).max(20).default(3),
        name: z.string().optional().describe("Instead list the full paths of all objects whose name contains this"),
        component: z.string().optional().describe("Instead list the full paths of all objects with this component"),
      },
      annotations: { readOnlyHint: true },
    },
    async (a) => text(await read("hierarchy", a)),
  );

  server.registerTool(
    "unity_inspect",
    {
      description:
        "Show the serialized property names and values that unity_edit and unity_edit_assets can set, of a scene object, an object " +
        "in a prefab, or an asset.",
      inputSchema: {
        path: z.string().optional().describe("Object in the open scenes or the prefab"),
        component: z.string().optional().describe("Only this component"),
        prefab: prefabParam,
        asset: z.string().optional().describe("Inspect an asset instead: material, ScriptableObject, ..."),
        importer: z.boolean().optional().describe("With asset: show its import settings"),
      },
      annotations: { readOnlyHint: true },
    },
    async (a) => {
      if (!a.path === !a.asset) throw new Error('Pass either "path" or "asset".');
      return text(await read("inspect", a));
    },
  );

  server.registerTool(
    "unity_find_assets",
    {
      description:
        "Search assets by name, type or label, or find out what an asset uses and what uses it, e.g. before changing or deleting it.",
      inputSchema: {
        search: z.string().optional().describe('As in the Project window: "orc", "t:Prefab orc", "l:label", "t:Material"'),
        folder: z.string().default("Assets"),
        usagesOf: z.string().optional().describe("Instead show the dependencies of this asset, in both directions"),
        limit: z.number().int().min(1).max(500).default(100),
      },
      annotations: { readOnlyHint: true },
    },
    async ({ usagesOf, ...a }) => {
      // The first search for usages indexes the whole project.
      if (usagesOf) return text(await read("asset_usages", { asset: usagesOf, limit: a.limit }, 300_000));
      return text(await read("find_assets", a));
    },
  );

  server.registerTool(
    "unity_check",
    {
      description:
        "Find problems in the open scenes and optionally all prefabs: missing scripts, broken references, missing prefabs, pink " +
        "materials, fields nobody assigned, missing EventSystem or camera, several audio listeners. Objects of one scene or prefab " +
        "that share a problem are counted, not listed. Run it before finishing a task.",
      inputSchema: {
        prefabs: z.boolean().default(false).describe("Also check every prefab in Assets"),
        limit: z.number().int().min(1).max(500).default(100),
      },
      annotations: { readOnlyHint: true },
    },
    async (a) => text(await read("check", a, 300_000)),
  );

  server.registerTool(
    "unity_screenshot",
    {
      description:
        'See the project. "game" is the main camera (including UI while playing), "scene" is the scene view, "object" shows one ' +
        "object without its surroundings from the front, right, top and at an angle in a single image.",
      inputSchema: {
        view: z.enum(["game", "scene", "object"]).default("game"),
        path: z.string().optional().describe('Object to show, for view "object"'),
        size: z.number().int().min(128).max(2048).default(1024).describe("Longest side in pixels"),
      },
      annotations: { readOnlyHint: true },
    },
    async (a) => {
      if (a.view === "object" && !a.path) throw new Error('View "object" needs a path.');
      const { image, mime, ...info } = await read<Image>("screenshot", a);
      return withImages(info, [{ image, mime }]);
    },
  );

  // ---- Change ----

  server.registerTool(
    "unity_edit",
    {
      description:
        "Change a scene or a prefab with a list of operations that succeed or fail together; a failure undoes them all. In a scene, " +
        "the user can undo the result with Ctrl+Z, edits stay unsaved until save_scene, and save_prefab and save_scene must come " +
        "last. A prefab is saved automatically, and all its paths start with the name of its root object.",
      inputSchema: {
        agent: agentOptional,
        scene: z.string().optional().describe("Path of an open scene; default is the active one"),
        prefab: z.string().optional().describe("Edit this prefab asset instead of a scene"),
        ops: z.array(editOp).min(1),
      },
    },
    async ({ agent, scene, prefab, ops }) => {
      if (scene && prefab) throw new Error('Pass either "scene" or "prefab".');
      const { board, unity, self } = ctx();
      // Pin the scene so that the locks we check are for the scene Unity edits.
      const target = prefab ?? scene ?? (await readStatus()).activeScene;
      board.assertWritable(agent ?? self(), [EDITOR, ...ops.flatMap((op) => touched(op, target))]);
      return text(await unity.call("edit", { ...(prefab ? { prefab } : { scene: target }), ops }));
    },
  );

  server.registerTool(
    "unity_edit_assets",
    {
      description:
        "Create, change, copy, move and delete assets such as materials and ScriptableObjects. Takes effect and is saved at once. " +
        "Operations run in order; if one fails, the earlier ones remain. Deleted assets go to the system's trash.",
      inputSchema: { agent: agentOptional, ops: z.array(assetOp).min(1) },
    },
    async ({ agent, ops }) => {
      const { board, unity, self } = ctx();
      board.assertWritable(agent ?? self(), [EDITOR, ...ops.flatMap(assetsTouched)]);
      return text(await unity.call("edit_assets", { ops }, { timeoutMs: 300_000 }));
    },
  );

  server.registerTool(
    "unity_open_scene",
    {
      description:
        "Open or create a scene. All agents share the editor, so scenes open next to the ones already open unless you replace them.",
      inputSchema: {
        agent: agentOptional,
        scene: z.string().describe("Assets/... .unity"),
        create: z.boolean().default(false),
        replace: z.boolean().default(false).describe("Close the other scenes. Refused while they have unsaved changes or locks."),
      },
    },
    async ({ agent, scene, create, replace }) => {
      const { board, unity, self } = ctx();
      const open = replace ? (await readStatus()).scenes.map((s) => s.path).filter(Boolean) : [];
      board.assertWritable(agent ?? self(), [EDITOR, ...open, ...(create ? [scene] : [])]);
      return text(await unity.call("open_scene", { scene, create, replace }));
    },
  );

  server.registerTool(
    "unity_compile",
    {
      description: "Import changed files, compile scripts and wait for the result. Returns the compile errors, if any.",
      inputSchema: {
        agent: agentOptional,
        timeout: z.number().int().min(10).max(900).default(300).describe("Seconds"),
      },
    },
    async ({ agent, timeout }, extra) => {
      const { board, self } = ctx();
      const who = agent ?? self();
      board.assertWritable(who, [EDITOR]);
      return text(await compile(who, timeout, extra));
    },
  );

  server.registerTool(
    "unity_call",
    {
      description:
        "Call a static method of the project's own scripts in the editor and return its result, e.g. the project's build script or a " +
        "level generator. Keeps the editor busy until it returns; its Debug.Log output is included. For something you need only " +
        "once, unity_code is quicker.",
      inputSchema: {
        agent: agentOptional,
        method: z.string().describe("Namespace.Type.Method"),
        args: z.array(z.unknown()).default([]).describe("Strings, numbers, booleans, enum names or arrays of them"),
        timeout: z.number().int().min(5).max(3600).default(120).describe("Seconds"),
      },
    },
    ({ agent, method, args, timeout }, extra) => runInEditor(agent, "call", { method, args }, timeout, extra),
  );

  server.registerTool(
    "unity_code",
    {
      description:
        "Run C# statements in the editor and return their result, without a file in the project and without a script reload. For " +
        "everything the other tools do not cover: terrain, tilemaps, animator controllers, lighting, NavMesh, importers, questions " +
        "about many objects at once. All of the editor API and the project's public types are available. `return` a value to see " +
        "it; Debug.Log output is included. `await` works, e.g. for package requests or baking. It changes the project directly: use " +
        "Undo, EditorUtility.SetDirty and EditorSceneManager.MarkSceneDirty as in any editor script, and lock what you change. If it " +
        "throws, what it recorded with Undo is taken back, except in code with await. Prefer unity_edit and unity_edit_assets where they suffice.",
      inputSchema: {
        agent: agentOptional,
        code: z.string().max(100_000).describe(
          "Statements, not a class. Local functions are fine. Common namespaces are imported; put further using lines at the top"),
        timeout: z.number().int().min(5).max(3600).default(120).describe("Seconds"),
      },
      annotations: { destructiveHint: true },
    },
    ({ agent, code, timeout }, extra) => runInEditor(agent, "code", { code }, timeout, extra),
  );

  server.registerTool(
    "unity_examples",
    {
      description:
        "Get C# code for unity_code that is tested with this version and avoids the usual traps. Adapt it to the task: names, " +
        "sizes, assets. Worth a look before the first time you do one of these:\n" +
        [...examples].map(([topic, { summary }]) => `- ${topic}: ${summary}`).join("\n"),
      inputSchema: { topics: z.array(z.enum([...examples.keys()] as [string, ...string[]])).min(1).max(4) },
      annotations: { readOnlyHint: true },
    },
    async ({ topics }) => ({
      content: topics.map((topic) => ({ type: "text" as const, text: `// ${topic}\n${examples.get(topic)!.code}` })),
    }),
  );

  /** Runs code of the project or of the agent while nobody else uses the editor. */
  async function runInEditor(agent: string | undefined, command: string, params: object, timeout: number, extra: Extra) {
    const { board, unity, self } = ctx();
    const who = agent ?? self();
    board.lock(who, [EDITOR]);
    const start = Date.now();
    const alive = setInterval(() => {
      board.heartbeat(who);
      progress(extra, (Date.now() - start) / 1000).catch(() => {});
    }, 10_000);
    try {
      return text(await unity.call(command, params, { timeoutMs: timeout * 1000 }));
    } finally {
      clearInterval(alive);
      board.unlock(who, [EDITOR]);
    }
  }

  // ---- Test ----

  server.registerTool(
    "unity_test",
    {
      description:
        "Run the project's tests with the Unity Test Framework and return the failures. Needs saved scenes. Blocks other agents' " +
        "edits while it runs.",
      inputSchema: {
        agent: agentOptional,
        mode: z.enum(["edit", "play"]).default("edit"),
        tests: z.array(z.string()).optional().describe("Full test names, or prefixes such as a namespace or class; default is all"),
        timeout: z.number().int().min(5).max(1800).default(300).describe("Seconds"),
      },
    },
    async ({ agent, ...params }, extra) => {
      const { report } = await runExclusively<object>(
        { start: "tests_start", status: "tests_status", stop: "tests_stop", name: "test run" },
        agent ?? ctx().self(), params, 30, extra,
      );
      return text(report);
    },
  );

  server.registerTool(
    "unity_playtest",
    {
      description:
        "Play the game: enter play mode, run the steps with simulated input, and report checks, console errors, performance and " +
        "screenshots. Fails on a failed check or any error or exception in the console. Leaves play mode afterwards and blocks " +
        "other agents' edits meanwhile, so keep it short. hold, mouse and monkey only reach scripts that use the Input System; the " +
        "report warns if some do not. click_ui needs uGUI.",
      inputSchema: {
        agent: agentOptional,
        steps: z.array(playStep).min(1),
        scene: z.string().optional().describe("Scene to start in; default is what is open"),
        allowErrors: z.boolean().default(false).describe("Do not fail on console errors"),
        profile: z.boolean().default(false).describe(
          "Also report which scripts and engine parts cost the most time and garbage per frame. Slows the game down a little"),
        timeout: z.number().int().min(5).max(600).default(120).describe("Seconds for the whole test"),
      },
    },
    async ({ agent, ...params }, extra) => {
      const { dir, board, self } = ctx();
      const who = agent ?? self();
      // Unity enforces the timeout itself. The margin covers entering and leaving play mode.
      const { id, report } = await runExclusively<{ passed: boolean; images: Image[] } & Record<string, unknown>>(
        { start: "playtest_start", status: "playtest_status", stop: "playtest_stop", name: "playtest" },
        who, params, 90, extra,
      );
      const { images, ...rest } = report;
      const folder = join(dir, "playtests", id);
      mkdirSync(folder, { recursive: true });
      writeFileSync(join(folder, "report.json"), JSON.stringify({ ...rest, images: images.map((i) => i.label) }));
      board.recordPlaytest(id, who, report.passed);
      return withImages({ id, ...rest }, images);
    },
  );
}
