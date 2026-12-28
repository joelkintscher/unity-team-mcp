import { overlaps } from "./resources.js";

export interface PlanNode {
  id: string;
  dependsOn: string[];
  resources: string[];
  priority: number;
}

export interface PlanAnalysis {
  /** Groups of tasks that can run at the same time, in order. */
  waves: string[][];
  /** How many agents can be kept busy at the widest point. */
  suggestedAgents: number;
  /** Longest dependency chain; adding agents cannot make the plan shorter than this. */
  criticalPath: string[];
  /** Tasks that could run in parallel but touch the same resources. */
  contention: { tasks: [string, string]; resource: string }[];
}

/** Length of the longest chain of tasks that starts at each task. */
export function chainLengths(nodes: PlanNode[]): Map<string, number> {
  const dependents = new Map<string, string[]>(nodes.map((n) => [n.id, []]));
  for (const n of nodes) for (const d of n.dependsOn) dependents.get(d)?.push(n.id);

  const lengths = new Map<string, number>();
  const visiting = new Set<string>();
  const visit = (id: string): number => {
    const known = lengths.get(id);
    if (known !== undefined) return known;
    if (visiting.has(id)) throw new Error(`Dependency cycle: ${[...visiting, id].join(" -> ")}`);
    visiting.add(id);
    const length = 1 + Math.max(0, ...dependents.get(id)!.map(visit));
    visiting.delete(id);
    lengths.set(id, length);
    return length;
  };
  for (const n of nodes) visit(n.id);
  return lengths;
}

export function firstOverlap(a: string[], b: string[]): string | undefined {
  return a.find((x) => b.some((y) => overlaps(x, y)));
}

/** Most important first: explicit priority, then whatever holds up the most follow-up work. */
export function byUrgency(lengths: Map<string, number>) {
  return (a: PlanNode, b: PlanNode) =>
    b.priority - a.priority || lengths.get(b.id)! - lengths.get(a.id)! || a.id.localeCompare(b.id);
}

export function analyzePlan(nodes: PlanNode[]): PlanAnalysis {
  const lengths = chainLengths(nodes);
  const order = byUrgency(lengths);
  const ids = new Set(nodes.map((n) => n.id));
  const done = new Set<string>();
  const waves: string[][] = [];
  const contention: PlanAnalysis["contention"] = [];
  const seen = new Set<string>();
  let remaining = [...nodes].sort(order);

  while (remaining.length) {
    const ready = remaining.filter((n) => n.dependsOn.every((d) => done.has(d) || !ids.has(d)));
    const wave: PlanNode[] = [];
    for (const n of ready) {
      let blocked = false;
      for (const other of wave) {
        const resource = firstOverlap(n.resources, other.resources);
        if (!resource) continue;
        blocked = true;
        const key = `${other.id}\n${n.id}`;
        if (!seen.has(key)) contention.push({ tasks: [other.id, n.id], resource });
        seen.add(key);
      }
      if (!blocked) wave.push(n);
    }
    for (const n of wave) done.add(n.id);
    waves.push(wave.map((n) => n.id));
    remaining = remaining.filter((n) => !done.has(n.id));
  }

  const criticalPath: string[] = [];
  let step = nodes.toSorted((a, b) => lengths.get(b.id)! - lengths.get(a.id)!)[0];
  while (step) {
    const current: PlanNode = step;
    criticalPath.push(current.id);
    step = nodes.find((n) => n.dependsOn.includes(current.id) && lengths.get(n.id) === lengths.get(current.id)! - 1);
  }

  return { waves, suggestedAgents: Math.max(0, ...waves.map((w) => w.length)), criticalPath, contention };
}
