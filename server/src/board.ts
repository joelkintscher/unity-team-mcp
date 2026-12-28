import { randomBytes } from "node:crypto";
import { renameSync, writeFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import { analyzePlan, byUrgency, chainLengths, type PlanAnalysis, type PlanNode } from "./plan.js";
import { normalizeResource, overlaps } from "./resources.js";

export interface TaskInput {
  id: string;
  title: string;
  description: string;
  role?: string;
  dependsOn?: string[];
  resources?: string[];
  priority?: number;
  requiresPlaytest?: boolean;
}

export type TaskStatus = "open" | "active" | "done" | "failed";

export interface Task extends PlanNode {
  title: string;
  description: string;
  role: string | null;
  requiresPlaytest: boolean;
  status: TaskStatus;
  assignee: string | null;
  claimedAt: number | null;
  result: string | null;
}

interface Lock {
  resource: string;
  agent: string;
  task: string | null;
}

export type ClaimResult =
  | { claimed: Task; handoffs: { task: string; title: string; result: string | null }[] }
  | {
      claimed: null;
      reason: string;
      allDone: boolean;
      /** Whether others are still working, so that something may become available. */
      othersActive: boolean;
    };

/**
 * Shared state of the agent team. Every MCP client starts its own server process, so the state lives in a
 * SQLite file inside the Unity project and every operation is one IMMEDIATE transaction.
 */
export class Board {
  private readonly db: DatabaseSync;

  constructor(
    file: string,
    private readonly leaseMs: number,
    private readonly now: () => number = Date.now,
    /** Kept up to date with a summary for the Unity window, which cannot read SQLite. */
    private readonly summaryFile?: string,
  ) {
    this.db = new DatabaseSync(file);
    this.db.exec("PRAGMA busy_timeout = 5000");
    this.db.exec("PRAGMA journal_mode = WAL");
    this.db.exec("PRAGMA foreign_keys = ON");
    this.tx(() =>
      this.db.exec(`
        CREATE TABLE IF NOT EXISTS agents (
          id TEXT PRIMARY KEY, name TEXT NOT NULL, role TEXT, last_seen INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS tasks (
          id TEXT PRIMARY KEY, title TEXT NOT NULL, description TEXT NOT NULL, role TEXT,
          depends_on TEXT NOT NULL, resources TEXT NOT NULL, priority INTEGER NOT NULL,
          requires_playtest INTEGER NOT NULL, status TEXT NOT NULL DEFAULT 'open',
          assignee TEXT, claimed_at INTEGER, result TEXT);
        CREATE TABLE IF NOT EXISTS locks (
          resource TEXT NOT NULL, agent TEXT NOT NULL REFERENCES agents(id) ON DELETE CASCADE,
          task TEXT, PRIMARY KEY (resource, agent));
        CREATE TABLE IF NOT EXISTS playtests (
          id TEXT PRIMARY KEY, agent TEXT NOT NULL, passed INTEGER NOT NULL, finished_at INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS events (
          seq INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, agent TEXT, text TEXT NOT NULL);
      `),
    );
  }

  close() {
    this.db.close();
  }

  join(name: string, role?: string): string {
    const slug = name.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "") || "agent";
    const id = `${slug}-${randomBytes(3).toString("hex")}`;
    this.tx(() => {
      this.db.prepare("INSERT INTO agents VALUES (?, ?, ?, ?)").run(id, name, role ?? null, this.now());
      this.log(id, `joined${role ? ` as ${role}` : ""}`);
    });
    return id;
  }

  /** Adds tasks and analyzes how all unfinished work can be parallelized. */
  plan(inputs: TaskInput[], agent?: string): PlanAnalysis {
    return this.tx(() => {
      if (agent) this.touch(agent);
      const known = new Set(this.tasks().map((t) => t.id));
      for (const t of inputs) {
        if (known.has(t.id)) throw new Error(`Task id "${t.id}" already exists.`);
        known.add(t.id);
      }
      const insert = this.db.prepare(
        `INSERT INTO tasks (id, title, description, role, depends_on, resources, priority, requires_playtest)
         VALUES (?, ?, ?, ?, ?, ?, ?, ?)`,
      );
      for (const t of inputs) {
        const missing = (t.dependsOn ?? []).filter((d) => !known.has(d));
        if (missing.length) throw new Error(`Task "${t.id}" depends on unknown task(s): ${missing.join(", ")}`);
        insert.run(
          t.id, t.title, t.description, t.role ?? null,
          JSON.stringify([...new Set(t.dependsOn ?? [])]),
          JSON.stringify([...new Set((t.resources ?? []).map(normalizeResource))]),
          t.priority ?? 0, t.requiresPlaytest ? 1 : 0,
        );
      }
      // Throws on cycles, which rolls the inserts back.
      const analysis = analyzePlan(this.tasks().filter((t) => t.status !== "done"));
      this.log(agent ?? null, `planned ${inputs.length} task(s): ${inputs.map((t) => t.id).join(", ")}`);
      return analysis;
    });
  }

  /** Atomically claims the most urgent task the agent can start now, together with its resource locks. */
  claim(agent: string, wanted?: string): ClaimResult {
    return this.tx(() => {
      const role = this.touch(agent);
      const tasks = this.tasks();
      const byId = new Map(tasks.map((t) => [t.id, t]));
      const handoffs = (t: Task) =>
        t.dependsOn.map((d) => ({ task: d, title: byId.get(d)!.title, result: byId.get(d)!.result }));

      const current = tasks.find((t) => t.status === "active" && t.assignee === agent);
      if (current) {
        if (wanted && wanted !== current.id) {
          throw new Error(`You are still working on "${current.id}". Finish or release it with task_update first.`);
        }
        return { claimed: current, handoffs: handoffs(current) };
      }
      if (wanted && !byId.has(wanted)) throw new Error(`Unknown task "${wanted}".`);

      const lengths = chainLengths(tasks);
      const candidates = tasks.filter((t) => (wanted ? t.id === wanted : t.status === "open")).sort(byUrgency(lengths));
      const reasons: string[] = [];
      for (const t of candidates) {
        if (t.status !== "open") {
          reasons.push(`${t.id}: is ${t.status}${t.status === "active" ? ` (${t.assignee})` : ""}`);
          continue;
        }
        const waiting = t.dependsOn.filter((d) => byId.get(d)!.status !== "done");
        if (waiting.length) {
          reasons.push(`${t.id}: waits for ${waiting.map((d) => `${d} (${byId.get(d)!.status})`).join(", ")}`);
          continue;
        }
        if (!wanted && t.role && t.role !== role) {
          reasons.push(`${t.id}: needs role "${t.role}"`);
          continue;
        }
        const conflict = this.conflict(agent, t.resources);
        if (conflict) {
          reasons.push(`${t.id}: ${conflict.resource} is locked by ${conflict.agent}`);
          continue;
        }
        this.db
          .prepare("UPDATE tasks SET status = 'active', assignee = ?, claimed_at = ?, result = NULL WHERE id = ?")
          .run(agent, this.now(), t.id);
        for (const r of t.resources) this.addLock(r, agent, t.id);
        this.log(agent, `started ${t.id}`);
        return { claimed: this.tasks().find((x) => x.id === t.id)!, handoffs: handoffs(t) };
      }

      const active = tasks.filter((t) => t.status === "active");
      const none = (reason: string, allDone: boolean): ClaimResult => ({
        claimed: null,
        reason,
        allDone,
        othersActive: active.length > 0,
      });
      if (reasons.length) return none(reasons.join("; "), false);
      const failed = tasks.filter((t) => t.status === "failed");
      if (active.length || failed.length) {
        const parts = [
          ...active.map((t) => `${t.id}: active (${t.assignee})`),
          ...failed.map((t) => `${t.id}: failed (${t.result ?? "no details"})`),
        ];
        return none(`No open tasks. ${parts.join("; ")}`, false);
      }
      return none(tasks.length ? "All tasks are done." : "The board is empty.", true);
    });
  }

  /** "open" releases an active task or reopens a failed one. */
  update(agent: string, taskId: string, status: "done" | "failed" | "open", result?: string): Task {
    return this.tx(() => {
      this.touch(agent);
      const task = this.tasks().find((t) => t.id === taskId);
      if (!task) throw new Error(`Unknown task "${taskId}".`);
      const reopening = status === "open" && task.status === "failed";
      if (!reopening && (task.status !== "active" || task.assignee !== agent)) {
        throw new Error(
          task.status === "active"
            ? `Task "${taskId}" belongs to ${task.assignee}.`
            : `Task "${taskId}" is ${task.status}, not active. If your lease expired, claim it again with task_next.`,
        );
      }
      if (status === "done" && task.requiresPlaytest) {
        const passed = this.db
          .prepare("SELECT 1 FROM playtests WHERE agent = ? AND passed = 1 AND finished_at >= ? LIMIT 1")
          .get(agent, task.claimedAt);
        if (!passed) {
          throw new Error(
            `Task "${taskId}" requires a passing playtest. Run unity_playtest with agent "${agent}" and fix what it finds first.`,
          );
        }
      }
      this.db
        .prepare("UPDATE tasks SET status = ?, assignee = ?, claimed_at = ?, result = ? WHERE id = ?")
        .run(status, status === "open" ? null : agent, status === "open" ? null : task.claimedAt, result ?? null, taskId);
      this.db.prepare("DELETE FROM locks WHERE task = ?").run(taskId);
      this.log(agent, `${status === "open" ? "reopened" : status} ${taskId}${result ? `: ${result}` : ""}`);
      return this.tasks().find((t) => t.id === taskId)!;
    });
  }

  task(id: string): Task {
    const task = this.tx(() => this.tasks().find((t) => t.id === id), "DEFERRED");
    if (!task) throw new Error(`Unknown task "${id}".`);
    return task;
  }

  /** All tasks but this one. */
  others(id: string): Task[] {
    return this.tx(() => this.tasks(), "DEFERRED").filter((t) => t.id !== id);
  }

  /** Throws unless the agent may undo this task's work now. */
  assertUndoable(agent: string, id: string) {
    const task = this.task(id);
    if (task.status === "active" && task.assignee !== agent) throw new Error(`Task "${id}" belongs to ${task.assignee}.`);
    const built = this.others(id).filter((t) => t.dependsOn.includes(id) && (t.status === "active" || t.status === "done"));
    if (built.length) throw new Error(`Other tasks build on "${id}": ${built.map((t) => t.id).join(", ")}. Undo them first.`);
  }

  /** Puts a task whose work was undone back on the board. */
  reopen(agent: string, id: string) {
    this.tx(() => {
      this.touch(agent);
      this.db.prepare("UPDATE tasks SET status = 'open', assignee = NULL, claimed_at = NULL, result = NULL WHERE id = ?").run(id);
      this.db.prepare("DELETE FROM locks WHERE task = ?").run(id);
      this.log(agent, `undid ${id}`);
    });
  }

  lock(agent: string, resources: string[]) {
    this.tx(() => {
      this.touch(agent);
      const wanted = resources.map(normalizeResource);
      this.assertNoConflict(agent, wanted);
      for (const r of wanted) this.addLock(r, agent, null);
    });
  }

  /** Releases locks taken with lock(); locks that belong to a task are released by finishing the task. */
  unlock(agent: string, resources: string[]): string[] {
    return this.tx(() => {
      this.touch(agent);
      const drop = this.db.prepare("DELETE FROM locks WHERE lower(resource) = lower(?) AND agent = ? AND task IS NULL");
      return resources.map(normalizeResource).filter((r) => drop.run(r, agent).changes > 0);
    });
  }

  /** Throws if another agent holds a lock that overlaps one of the resources. Also renews the agent's lease. */
  assertWritable(agent: string, resources: string[]) {
    this.tx(() => {
      this.touch(agent);
      this.assertNoConflict(agent, resources.map(normalizeResource));
    });
  }

  heartbeat(agent: string) {
    this.tx(() => this.touch(agent));
  }

  recordPlaytest(id: string, agent: string, passed: boolean) {
    this.tx(() => {
      this.touch(agent);
      this.db.prepare("INSERT INTO playtests VALUES (?, ?, ?, ?)").run(id, agent, passed ? 1 : 0, this.now());
      this.log(agent, `playtest ${id} ${passed ? "passed" : "failed"}`);
    });
  }

  note(agent: string, text: string) {
    this.tx(() => {
      this.touch(agent);
      this.log(agent, `note: ${text}`);
    });
  }

  status(events = 20) {
    return this.tx(() => {
      const now = this.now();
      return {
        agents: this.db
          .prepare("SELECT id, role, last_seen FROM agents ORDER BY rowid")
          .all()
          .map((a) => ({ id: a.id, role: a.role, idleSeconds: Math.round((now - Number(a.last_seen)) / 1000) })),
        tasks: this.tasks().map(({ description, claimedAt, ...t }) => t),
        locks: this.locks(),
        events: this.db
          .prepare("SELECT at, agent, text FROM events ORDER BY seq DESC LIMIT ?")
          .all(events)
          .reverse()
          .map((e) => ({ at: new Date(Number(e.at)).toISOString(), agent: e.agent, text: e.text })),
      };
    });
  }

  /** Everything the dashboard shows. Only reads, and holds no write lock that could slow agents down. */
  snapshot() {
    return this.tx(
      () => ({
        leaseMs: this.leaseMs,
        agents: this.db.prepare("SELECT id, role, last_seen AS lastSeen FROM agents ORDER BY rowid").all(),
        tasks: this.tasks(),
        locks: this.locks(),
        playtests: this.db
          .prepare("SELECT id, agent, passed, finished_at AS finishedAt FROM playtests ORDER BY finished_at DESC, rowid DESC LIMIT 6")
          .all()
          .map((p) => ({ id: p.id as string, agent: p.agent as string, passed: p.passed === 1, finishedAt: p.finishedAt as number })),
        events: this.db.prepare("SELECT seq, at, agent, text FROM events ORDER BY seq DESC LIMIT 30").all(),
      }),
      "DEFERRED",
    );
  }

  /** Removes finished tasks that nothing unfinished depends on, or everything. Returns the removed ids. */
  clear(everything: boolean): string[] {
    return this.tx(() => {
      const tasks = this.tasks();
      const needed = new Set(tasks.filter((t) => t.status !== "done").flatMap((t) => t.dependsOn));
      const drop = tasks.filter((t) => everything || (t.status === "done" && !needed.has(t.id)));
      for (const t of drop) {
        this.db.prepare("DELETE FROM locks WHERE task = ?").run(t.id);
        this.db.prepare("DELETE FROM tasks WHERE id = ?").run(t.id);
      }
      // A finished task may depend on one that was just removed.
      const gone = new Set(drop.map((t) => t.id));
      for (const t of tasks) {
        if (gone.has(t.id) || !t.dependsOn.some((d) => gone.has(d))) continue;
        this.db
          .prepare("UPDATE tasks SET depends_on = ? WHERE id = ?")
          .run(JSON.stringify(t.dependsOn.filter((d) => !gone.has(d))), t.id);
      }
      return [...gone];
    });
  }

  private tx<T>(fn: () => T, mode: "IMMEDIATE" | "DEFERRED" = "IMMEDIATE"): T {
    this.db.exec(`BEGIN ${mode}`);
    try {
      const result = fn();
      // Written under the database's write lock, so that processes cannot overwrite newer summaries with older ones.
      if (mode === "IMMEDIATE") this.writeSummary();
      this.db.exec("COMMIT");
      return result;
    } catch (e) {
      this.db.exec("ROLLBACK");
      throw e;
    }
  }

  private writeSummary() {
    if (!this.summaryFile) return;
    const tasks = this.tasks();
    const working = new Map(tasks.filter((t) => t.status === "active").map((t) => [t.assignee, t.title]));
    const summary = {
      leaseMs: this.leaseMs,
      done: tasks.filter((t) => t.status === "done").length,
      total: tasks.length,
      agents: this.db
        .prepare("SELECT id, last_seen FROM agents WHERE last_seen >= ? ORDER BY rowid")
        .all(this.now() - this.leaseMs)
        .map((a) => ({ id: a.id, lastSeen: a.last_seen, task: working.get(a.id as string) ?? null })),
    };
    try {
      writeFileSync(`${this.summaryFile}.tmp`, JSON.stringify(summary));
      renameSync(`${this.summaryFile}.tmp`, this.summaryFile);
    } catch {
      // Only a display. Windows refuses the rename while someone reads the file; the next change writes it again.
    }
  }

  /** Renews the caller's lease, then frees the work of agents that went silent. Returns the agent's role. */
  private touch(agent: string): string | null {
    const row = this.db.prepare("UPDATE agents SET last_seen = ? WHERE id = ? RETURNING role").get(this.now(), agent);
    if (!row) throw new Error(`Unknown agent "${agent}". Call team_join first and use the id it returns.`);
    const expired = this.db.prepare("SELECT id FROM agents WHERE last_seen < ?").all(this.now() - this.leaseMs);
    for (const { id } of expired) {
      const locks = this.db.prepare("DELETE FROM locks WHERE agent = ?").run(id!).changes;
      const tasks = this.db
        .prepare("UPDATE tasks SET status = 'open', assignee = NULL, claimed_at = NULL WHERE assignee = ? AND status = 'active'")
        .run(id!).changes;
      if (Number(locks) + Number(tasks) > 0) this.log(String(id), "went silent; its tasks and locks were released");
    }
    return row.role as string | null;
  }

  private tasks(): Task[] {
    return this.db.prepare("SELECT * FROM tasks ORDER BY rowid").all().map((r) => ({
      id: r.id as string,
      title: r.title as string,
      description: r.description as string,
      role: r.role as string | null,
      dependsOn: JSON.parse(r.depends_on as string),
      resources: JSON.parse(r.resources as string),
      priority: r.priority as number,
      requiresPlaytest: r.requires_playtest === 1,
      status: r.status as TaskStatus,
      assignee: r.assignee as string | null,
      claimedAt: r.claimed_at as number | null,
      result: r.result as string | null,
    }));
  }

  private locks(): Lock[] {
    return this.db
      .prepare("SELECT resource, agent, task FROM locks ORDER BY resource")
      .all()
      .map((l) => ({ ...l }) as unknown as Lock);
  }

  private addLock(resource: string, agent: string, task: string | null) {
    this.db.prepare("INSERT OR IGNORE INTO locks VALUES (?, ?, ?)").run(resource, agent, task);
  }

  private conflict(agent: string, resources: string[]): Lock | undefined {
    return this.locks().find((l) => l.agent !== agent && resources.some((r) => overlaps(r, l.resource)));
  }

  private assertNoConflict(agent: string, resources: string[]) {
    const c = this.conflict(agent, resources);
    if (c) {
      throw new Error(
        `"${c.resource}" is locked by ${c.agent}${c.task ? ` (task ${c.task})` : ""}. Work on something else or retry later.`,
      );
    }
  }

  private log(agent: string | null, text: string) {
    this.db.prepare("INSERT INTO events (at, agent, text) VALUES (?, ?, ?)").run(this.now(), agent, text);
  }
}
