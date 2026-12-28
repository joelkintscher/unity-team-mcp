#!/usr/bin/env node
import { randomBytes } from "node:crypto";
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import type { CallToolResult } from "@modelcontextprotocol/sdk/types.js";
import { z } from "zod";
import { Board } from "./board.js";
import { UnityBridge } from "./bridge.js";
import { Dashboard } from "./dashboard.js";
import { findProject, stateDir } from "./project.js";
import { EDITOR, normalizeResource, sceneObject } from "./resources.js";
import { editOp, playStep, type EditOp } from "./schemas.js";

interface EditorStatus {
  playing: boolean;
  busy: boolean;
  refreshId: string;
  compileErrors: string[];
  compileFailed: boolean;
  activeScene: string;
  scenes: { path: string; dirty: boolean }[];
}
interface Image {
  label?: string;
  image: string;
  mime: string;
}
interface PlaytestStatus {
  state: "running" | "finished" | "unknown";
  report?: { passed: boolean; images: Image[] } & Record<string, unknown>;
}

const INSTRUCTIONS = `Controls a running Unity 6 editor and coordinates several agents working on one project.

Working alone: use the unity_* tools directly; "agent" is optional.
Working as a team: one lead calls task_plan. Every agent, the lead included, calls team_join once and passes the returned id as "agent" to every call. Workers loop: task_next -> do the work -> task_update. Subagents that share this connection need their own ids.

- task_next locks the task's resources for you. Never edit files in Assets that another agent has locked: your file tools do not know about the locks, only the unity_* tools enforce them.
- After changing scripts, call unity_compile and fix every error before anything else. A broken script blocks the whole team.
- Prove gameplay changes with unity_playtest rather than assuming they work.
- An agent that makes no call for a while loses its tasks and locks. Call team_note during long work.`;

let context: { project: string; dir: string; board: Board; unity: UnityBridge; self: () => string } | undefined;
function ctx() {
  if (!context) {
    const project = findProject();
    const dir = stateDir(project);
    const leaseMinutes = Number(process.env.UNITY_MCP_LEASE_MINUTES || 20);
    if (!(leaseMinutes > 0)) throw new Error("UNITY_MCP_LEASE_MINUTES must be a positive number.");
    const board = new Board(join(dir, "board.db"), leaseMinutes * 60_000, Date.now, join(dir, "team.json"));
    let self: string | undefined;
    // Callers that never joined share one identity per connection, so locks still apply to them.
    context = { project, dir, board, unity: new UnityBridge(dir), self: () => (self ??= board.join("solo")) };
  }
  return context;
}

const agentRequired = z.string().describe("Your id from team_join");
const agentOptional = agentRequired.optional().describe("Your id from team_join; omit only when working alone");

const text = (value: unknown): CallToolResult => ({
  content: [{ type: "text", text: typeof value === "string" ? value : JSON.stringify(value) }],
});
const withImages = (value: unknown, images: Image[]): CallToolResult => ({
  content: [
    ...text(value).content,
    ...images.flatMap((i) => [
      ...(i.label ? [{ type: "text" as const, text: i.label }] : []),
      { type: "image" as const, data: i.image, mimeType: i.mime },
    ]),
  ],
});

const server = new McpServer({ name: "unity-mcp", version: "0.1.0" }, { instructions: INSTRUCTIONS });

// ---- Team ----

server.registerTool(
  "team_join",
  {
    description: "Register as an agent of the team. Returns the id to pass as \"agent\" in all other calls.",
    inputSchema: {
      name: z.string().min(1).describe("Short name, e.g. gameplay"),
      role: z.string().optional().describe("Specialty matched against task roles, e.g. gameplay, level, ui, qa"),
    },
  },
  async ({ name, role }) => text({ agent: ctx().board.join(name, role) }),
);

server.registerTool(
  "team_status",
  {
    description: "Show agents, tasks, locks and recent events, including notes and handoffs from other agents.",
    inputSchema: { events: z.number().int().min(0).max(200).default(20) },
    annotations: { readOnlyHint: true },
  },
  async ({ events }) => text(ctx().board.status(events)),
);

server.registerTool(
  "team_note",
  {
    description: "Tell the team something it needs to know, e.g. a changed interface. Also keeps your tasks and locks alive.",
    inputSchema: { agent: agentRequired, text: z.string().min(1) },
  },
  async (a) => {
    ctx().board.note(a.agent, a.text);
    return text("Noted.");
  },
);

server.registerTool(
  "task_plan",
  {
    description:
      "Split work into tasks. Returns which tasks can run in parallel, how many agents are worth starting, the critical path, " +
      "and where tasks compete for the same resources so you can split them better.",
    inputSchema: {
      agent: agentOptional,
      tasks: z
        .array(
          z.object({
            id: z.string().regex(/^[\w.-]+$/).describe("Short unique key, e.g. player-movement"),
            title: z.string().min(1),
            description: z.string().min(1).describe("Everything an agent without your context needs, including when it is done"),
            role: z.string().optional().describe("Only agents with this role pick it up automatically"),
            dependsOn: z.array(z.string()).optional(),
            resources: z
              .array(z.string())
              .optional()
              .describe(
                "What the task changes; locked while it is active. Files or folders (Assets/Scripts/Player), scenes " +
                  "(Assets/Scenes/Main.unity) or one branch of a scene (Assets/Scenes/Main.unity#Level/Enemies). Prefer branches: " +
                  "they let agents share a scene.",
              ),
            priority: z.number().int().optional().describe("Higher goes first; default 0"),
            requiresPlaytest: z.boolean().optional().describe("The task can only be finished after its agent passed a playtest"),
          }),
        )
        .min(1),
    },
  },
  async ({ agent, tasks }) => text(ctx().board.plan(tasks, agent)),
);

server.registerTool(
  "task_next",
  {
    description:
      "Claim the most urgent task that is ready and whose resources are free, and lock those resources. Includes the results " +
      "of the tasks it builds on. If nothing is available, says why. Returns your current task if you already have one.",
    inputSchema: { agent: agentRequired, task: z.string().optional().describe("Claim this specific task instead") },
  },
  async ({ agent, task }) => text(ctx().board.claim(agent, task)),
);

server.registerTool(
  "task_update",
  {
    description:
      "Finish your task (done), report that it cannot be completed (failed), or put it back (open). Releases its locks. " +
      "\"open\" also reopens a task that failed.",
    inputSchema: {
      agent: agentRequired,
      task: z.string(),
      status: z.enum(["done", "failed", "open"]),
      result: z.string().optional().describe("Handoff for the agents that build on this: what exists now, names, open points"),
    },
  },
  async ({ agent, task, status, result }) => {
    const t = ctx().board.update(agent, task, status, result);
    return text({ task: t.id, status: t.status });
  },
);

server.registerTool(
  "task_clear",
  {
    description: "Tidy the board: remove finished tasks that no unfinished task depends on, or every task.",
    inputSchema: { everything: z.boolean().default(false).describe("Also remove unfinished tasks. Ask the user first.") },
    annotations: { destructiveHint: true },
  },
  async ({ everything }) => text({ removed: ctx().board.clear(everything) }),
);

server.registerTool(
  "lock",
  {
    description: "Lock or unlock resources outside of a task. Tasks lock their own resources automatically.",
    inputSchema: {
      agent: agentRequired,
      action: z.enum(["acquire", "release"]),
      resources: z.array(z.string()).min(1),
    },
  },
  async ({ agent, action, resources }) => {
    const { board } = ctx();
    if (action === "release") return text({ released: board.unlock(agent, resources) });
    board.lock(agent, resources);
    return text({ acquired: resources.map(normalizeResource) });
  },
);

let dashboard: Promise<{ url: string }> | undefined;

server.registerTool(
  "dashboard",
  {
    description:
      "Start the live dashboard for the user and return its address: agents, tasks, locks, playtest images and events in the " +
      "browser. Give the user the link. Safe to call again; it runs as long as this session.",
  },
  async () => {
    const { project, dir, board } = ctx();
    dashboard ??= Dashboard.start(project, dir, board, { background: true });
    try {
      return text({ url: (await dashboard).url });
    } catch (e) {
      dashboard = undefined;
      throw e;
    }
  },
);

// ---- Unity: look ----

const readStatus = () => ctx().unity.call<EditorStatus>("status", {}, { readOnly: true });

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
  async (a) => text(await ctx().unity.call("console", a, { readOnly: true })),
);

server.registerTool(
  "unity_hierarchy",
  {
    description: "List objects of the open scenes with their components.",
    inputSchema: {
      path: z.string().optional().describe("Start below this object"),
      depth: z.number().int().min(1).max(20).default(3),
      name: z.string().optional().describe("Only objects whose name contains this, at any depth"),
    },
    annotations: { readOnlyHint: true },
  },
  async (a) => text(await ctx().unity.call("hierarchy", a, { readOnly: true })),
);

server.registerTool(
  "unity_inspect",
  {
    description: "Show an object's components with the serialized property names and values that unity_edit can set.",
    inputSchema: { path: z.string(), component: z.string().optional().describe("Only this component") },
    annotations: { readOnlyHint: true },
  },
  async (a) => text(await ctx().unity.call("inspect", a, { readOnly: true })),
);

server.registerTool(
  "unity_screenshot",
  {
    description:
      'See the project. "game" is the main camera (including UI while playing), "scene" is the scene view, "object" shows one ' +
      "object from the front, right, top and at an angle in a single image.",
    inputSchema: {
      view: z.enum(["game", "scene", "object"]).default("game"),
      path: z.string().optional().describe('Object to show, for view "object"'),
      size: z.number().int().min(128).max(2048).default(1024).describe("Longest side in pixels"),
    },
    annotations: { readOnlyHint: true },
  },
  async (a) => {
    if (a.view === "object" && !a.path) throw new Error('View "object" needs a path.');
    const { image, mime, ...info } = await ctx().unity.call<Image>("screenshot", a, { readOnly: true });
    return withImages(info, [{ image, mime }]);
  },
);

// ---- Unity: change ----

/** What an operation writes to, as lockable resources. */
function touched(op: EditOp, scene: string): string[] {
  const parentOf = (path: string) => path.split("/").slice(0, -1);
  switch (op.op) {
    case "save_scene":
      return op.asset ? [op.asset] : [];
    case "save_prefab":
      return [sceneObject(scene, op.path), op.asset];
    case "rename":
      return [sceneObject(scene, op.path), sceneObject(scene, [...parentOf(op.path), op.name].join("/"))];
    case "move": {
      const name = op.path.split("/").at(-1)!;
      return [sceneObject(scene, op.path), sceneObject(scene, op.parent ? `${op.parent}/${name}` : name)];
    }
    default:
      return [sceneObject(scene, op.path)];
  }
}

server.registerTool(
  "unity_edit",
  {
    description:
      "Change a scene with a list of operations that succeed or fail together; a failure undoes them all. The user can undo the " +
      "result with Ctrl+Z. save_prefab and save_scene must come last. Edits stay unsaved until save_scene.",
    inputSchema: {
      agent: agentOptional,
      scene: z.string().optional().describe("Path of an open scene; default is the active one"),
      ops: z.array(editOp).min(1),
    },
  },
  async ({ agent, scene, ops }) => {
    const { board, unity, self } = ctx();
    // Pin the scene so that the locks we check are for the scene Unity edits.
    const target = scene ?? (await readStatus()).activeScene;
    board.assertWritable(agent ?? self(), [EDITOR, ...ops.flatMap((op) => touched(op, target))]);
    return text(await unity.call("edit", { scene: target, ops }));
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
  async ({ agent, timeout }) => {
    const { board, unity, self } = ctx();
    const who = agent ?? self();
    board.assertWritable(who, [EDITOR]);
    const id = randomBytes(4).toString("hex");
    await unity.call("refresh", { id });
    const deadline = Date.now() + timeout * 1000;
    // Unity may report "idle" for a moment between importing, compiling and reloading.
    for (let idle = 0; Date.now() < deadline; ) {
      await sleep(300);
      const s = await readStatus();
      idle = s.refreshId === id && !s.busy ? idle + 1 : 0;
      if (idle < 2) continue;
      board.heartbeat(who);
      return text({ ok: !s.compileFailed && !s.compileErrors.length, errors: s.compileErrors });
    }
    throw new Error(`Unity was still busy after ${timeout}s. Check unity_status.`);
  },
);

server.registerTool(
  "unity_playtest",
  {
    description:
      "Play the game: enter play mode, run the steps with simulated input, and report checks, console errors, frame rate and " +
      "screenshots. Fails on a failed check or any error or exception in the console. Leaves play mode afterwards and blocks " +
      "other agents' edits meanwhile, so keep it short. hold, mouse and monkey only reach scripts that use the Input System; the report warns if " +
      "some do not. click_ui needs uGUI.",
    inputSchema: {
      agent: agentOptional,
      steps: z.array(playStep).min(1),
      scene: z.string().optional().describe("Scene to start in; default is what is open"),
      allowErrors: z.boolean().default(false).describe("Do not fail on console errors"),
      timeout: z.number().int().min(5).max(600).default(120).describe("Seconds for the whole test"),
    },
  },
  async ({ agent, ...test }, extra) => {
    const { dir, board, unity, self } = ctx();
    const who = agent ?? self();
    const id = `${Date.now().toString(36)}-${randomBytes(2).toString("hex")}`;
    board.lock(who, [EDITOR]);
    try {
      await unity.call("playtest_start", { id, ...test });
      const progressToken = extra._meta?.progressToken;
      // Unity enforces the timeout itself; the margin covers entering and leaving play mode.
      const deadline = Date.now() + (test.timeout + 90) * 1000;
      for (let tick = 1; ; tick++) {
        await sleep(500);
        const s = await unity.call<PlaytestStatus>("playtest_status", { id }, { readOnly: true });
        if (s.state === "finished") {
          const { images, ...report } = s.report!;
          const folder = join(dir, "playtests", id);
          mkdirSync(folder, { recursive: true });
          writeFileSync(join(folder, "report.json"), JSON.stringify({ ...report, images: images.map((i) => i.label) }));
          board.recordPlaytest(id, who, report.passed);
          return withImages({ id, ...report }, images);
        }
        if (s.state === "unknown") throw new Error("Unity lost track of the playtest. Was the editor restarted?");
        if (Date.now() > deadline) throw new Error("The playtest did not finish in time.");
        if (extra.signal.aborted) throw new Error("Cancelled.");
        if (tick % 10 === 0) {
          board.heartbeat(who);
          if (progressToken !== undefined) {
            await extra.sendNotification({ method: "notifications/progress", params: { progressToken, progress: tick / 2 } });
          }
        }
      }
    } catch (e) {
      // Do not leave the editor playing for the other agents. The original error matters more than this one.
      await unity.call("playtest_stop", { id }).catch(() => {});
      throw e;
    } finally {
      board.unlock(who, [EDITOR]);
    }
  },
);

// ---- Prompts ----

server.registerPrompt(
  "team",
  {
    description: "Split a goal across several agents and lead them to a tested result",
    argsSchema: { goal: z.string().describe("What to build or change") },
  },
  ({ goal }) => ({
    messages: [
      {
        role: "user",
        content: {
          type: "text",
          text: `Lead a team of agents that builds this in the Unity project: ${goal}

1. Look at the project first (unity_status, unity_hierarchy, the scripts that matter). Call team_join with role "lead". Call dashboard and give the user the link so they can follow along.
2. Create the plan with task_plan. Put shared interfaces and data types in an early task the others depend on. Give each task narrow resources, scene branches instead of whole scenes. Set requiresPlaytest on tasks that change gameplay. End with a "qa" task that depends on everything and plays through the result.
3. Read the analysis. If tasks compete for the same resources, consider splitting them differently.
4. Start as many subagents as suggestedAgents says, at most 4. Tell each one: call team_join with its own name and role, then repeat task_next -> work -> task_update until task_next reports allDone. If nothing is available yet, wait briefly and ask again.
5. Follow team_status. Reopen or replace failed tasks. When all are done, summarize what was built and what the last playtest showed.`,
        },
      },
    ],
  }),
);

if (process.argv[2] === "dashboard") {
  // Standalone, independent of any agent session.
  const { project, dir, board } = ctx();
  const { url, server: own } = await Dashboard.start(project, dir, board, { background: false });
  console.log(own ? `Dashboard: ${url} (Ctrl+C to stop)` : `The dashboard is already running: ${url}`);
} else {
  await server.connect(new StdioServerTransport());
}
