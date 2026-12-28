import { setTimeout as sleep } from "node:timers/promises";
import { z } from "zod";
import type { ClaimResult } from "./board.js";
import { agentOptional, agentRequired, ctx, progress, text, type Extra, type Server } from "./context.js";
import { Dashboard } from "./dashboard.js";
import { EDITOR, normalizeResource } from "./resources.js";
import { compile, readStatus } from "./unity-tools.js";

const MAX_FILES = 40;
const MAX_DIFF_CHARS = 30_000;

let dashboard: Promise<{ url: string }> | undefined;

export function registerTeamTools(server: Server) {
  server.registerTool(
    "team_join",
    {
      description: 'Register as an agent of the team. Returns the id to pass as "agent" in all other calls.',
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
              id: z.string().regex(/^\w[\w.-]*$/).describe("Short unique key, e.g. player-movement"),
              title: z.string().min(1),
              description: z.string().min(1).describe("Everything an agent without your context needs, including when it is done"),
              role: z.string().optional().describe("Only agents with this role pick it up automatically"),
              dependsOn: z.array(z.string()).optional(),
              resources: z
                .array(z.string())
                .optional()
                .describe(
                  "What the task changes; locked while it is active, and recorded so that the task can be reviewed and undone. " +
                    "Files or folders (Assets/Scripts/Player), scenes (Assets/Scenes/Main.unity) or one branch of a scene " +
                    "(Assets/Scenes/Main.unity#Level/Enemies). Prefer branches: they let agents share a scene.",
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
        "and changed files of the tasks it builds on. If nothing is available, says why. Returns your current task if you already have one.",
      inputSchema: {
        agent: agentRequired,
        task: z.string().optional().describe("Claim this specific task instead"),
        wait: z.number().int().min(0).max(300).default(0).describe("Seconds to wait for a task while others are still working"),
      },
    },
    async ({ agent, task, wait }, extra) => {
      const { board, history } = ctx();
      const claim = await waitForTask(() => board.claim(agent, task), wait, extra);
      if (!claim.claimed) return text(claim);
      history.begin(claim.claimed.id, claim.claimed.resources);
      const handoffs = claim.handoffs.map((h) => {
        const changes = history.changes(h.task, board.task(h.task).resources);
        return { ...h, files: changes?.filter((c) => !c.file.endsWith(".meta")).slice(0, MAX_FILES).map((c) => c.file) };
      });
      return text({ claimed: claim.claimed, handoffs });
    },
  );

  server.registerTool(
    "task_update",
    {
      description:
        "Finish your task (done), report that it cannot be completed (failed), or put it back (open). Releases its locks. " +
        '"open" also reopens a task that failed. A task cannot be done while its scenes have unsaved changes.',
      inputSchema: {
        agent: agentRequired,
        task: z.string(),
        status: z.enum(["done", "failed", "open"]),
        result: z.string().optional().describe("Handoff for the agents that build on this: what exists now, names, open points"),
      },
    },
    async ({ agent, task, status, result }) => {
      const { board, history, unity } = ctx();
      const { resources } = board.task(task);
      if (status === "done" && unity.isRunning()) await requireSaved(scenesOf(resources));
      const after = history.stateFor(task, resources);
      const wasActive = board.task(task).status === "active";
      const updated = board.update(agent, task, status, result);
      if (wasActive) history.end(task, after);
      return text({ task, status: updated.status });
    },
  );

  server.registerTool(
    "task_changes",
    {
      description: "Review what a task changed: its files, with a diff of scripts and other text files. Covers the task's resources only.",
      inputSchema: {
        task: z.string(),
        diff: z.boolean().default(true),
        file: z.string().optional().describe("Only this file"),
      },
      annotations: { readOnlyHint: true },
    },
    async ({ task, diff, file }) => {
      const { board, history } = ctx();
      const { resources } = board.task(task);
      const all = history.changes(task, resources);
      if (!all) return text({ task, changes: null, reason: history.missing(task) });
      const changes = all.filter((c) => (file ? c.file === file : !c.file.endsWith(".meta")));
      const later = history.changedSince(task, resources);
      let output = changes.length ? changes.map((c) => `${c.change}: ${c.file}`).join("\n") : "No changes in saved files.";
      for (const [other, files] of Object.entries(history.shared(task, resources, board.others(task)))) {
        output += `\n\nTask "${other}" ran at the same time and changed the same files: ${files.join(", ")}`;
      }
      if (later.length) output += `\n\nChanged again after the task ended, so the diff includes later work: ${later.join(", ")}`;
      if (diff) {
        for (const c of changes) {
          const body = history.diff(task, c.file);
          if (body) output += `\n\n--- ${c.file}\n${body}`;
        }
      }
      if (output.length > MAX_DIFF_CHARS) {
        output = `${output.slice(0, MAX_DIFF_CHARS)}\n... cut off. Pass "file" to see one file, or diff: false for the list.`;
      }
      return text(output);
    },
  );

  server.registerTool(
    "task_undo",
    {
      description:
        "Undo everything a task changed in its files and put the task back on the board. Refused if other tasks build on it or " +
        "changed the same files since it started; a scene is a single file here. The undone versions are kept in a folder it names.",
      inputSchema: {
        agent: agentRequired,
        task: z.string(),
        force: z.boolean().default(false).describe("Undo even though work of others in the same files is lost. Ask the user first."),
      },
      annotations: { destructiveHint: true },
    },
    async ({ agent, task, force }) => {
      const { board, history, unity } = ctx();
      const { resources } = board.task(task);
      const changes = history.changes(task, resources);
      if (!changes) throw new Error(history.missing(task));
      board.assertUndoable(agent, task);
      const later = history.changedSince(task, resources);
      if (later.length && !force) throw new Error(`Changed after the task ended: ${later.join(", ")}. Undoing would lose that work.`);
      const shared = Object.entries(history.shared(task, resources, board.others(task)));
      if (shared.length && !force) {
        const who = shared.map(([other, files]) => `"${other}" (${files.join(", ")})`).join(", ");
        throw new Error(`Other tasks changed the same files at the same time: ${who}. Undoing would lose their work.`);
      }
      board.assertWritable(agent, [EDITOR, ...changes.map((c) => c.file)]);

      const running = unity.isRunning();
      const scenes = changes.map((c) => c.file).filter((f) => f.endsWith(".unity"));
      if (running) {
        if ((await readStatus()).playing) throw new Error("Unity is in play mode. Wait until it ends.");
        await requireSaved([...scenes, ...scenesOf(resources)]);
      }
      const kept = history.undo(task, resources);
      board.reopen(agent, task);
      const summary = { undone: changes.length, keptIn: kept };
      if (!running || !changes.length) return text(summary);
      // Reopened before the import, or Unity would ask the user about scenes that changed on disk.
      if (scenes.length) await unity.call("reload_scenes", { scenes });
      return text({ ...summary, compile: await compile(agent, 300) });
    },
  );

  server.registerTool(
    "task_clear",
    {
      description: "Tidy the board: remove finished tasks that no unfinished task depends on, or every task. They can no longer be undone.",
      inputSchema: { everything: z.boolean().default(false).describe("Also remove unfinished tasks. Ask the user first.") },
      annotations: { destructiveHint: true },
    },
    async ({ everything }) => {
      const { board, history } = ctx();
      const removed = board.clear(everything);
      for (const id of removed) history.forget(id);
      return text({ removed: removed.length });
    },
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

  server.registerTool(
    "dashboard",
    {
      description:
        "Start the live dashboard for the user and return its address: agents, tasks, playtests and events in the browser. " +
        "Give the user the link. Safe to call again; it runs as long as this session.",
    },
    async () => {
      const { project, dir, board, history } = ctx();
      dashboard ??= Dashboard.start({ project, dir, board, history }, { background: true });
      try {
        return text({ url: (await dashboard).url });
      } catch (e) {
        dashboard = undefined;
        throw e;
      }
    },
  );
}

const scenesOf = (resources: string[]) => resources.map((r) => r.split("#")[0]!).filter((r) => r.toLowerCase().endsWith(".unity"));

/** Only saved files can be handed over, reviewed and undone. */
async function requireSaved(scenes: string[]) {
  if (!scenes.length) return;
  const wanted = new Set(scenes.map((s) => s.toLowerCase()));
  const unsaved = (await readStatus()).scenes.filter((s) => s.dirty && wanted.has(s.path.toLowerCase())).map((s) => s.path);
  if (unsaved.length) throw new Error(`Unsaved changes in ${unsaved.join(", ")}. Save with unity_edit (save_scene) first.`);
}

/** Retries while other agents work. A few quiet rounds are allowed, since one of them may be between two tasks. */
async function waitForTask(claim: () => ClaimResult, seconds: number, extra: Extra): Promise<ClaimResult> {
  const start = Date.now();
  for (let quiet = 0; ; ) {
    const result = claim();
    quiet = !result.claimed && result.othersActive ? 0 : quiet + 1;
    const elapsed = (Date.now() - start) / 1000;
    if (result.claimed || result.allDone || quiet > 3 || elapsed + 1 > seconds || extra.signal.aborted) return result;
    await sleep(1000);
    if (Math.round(elapsed) % 5 === 0) await progress(extra, elapsed);
  }
}
