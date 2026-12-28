const CONTEXT = 3;

type Op = { kind: " " | "-" | "+"; line: string };

/** Unified diff of two texts, without file headers. Uses Myers' algorithm. */
export function unifiedDiff(before: string, after: string): string {
  const ops = compare(lines(before), lines(after));
  const out: string[] = [];
  let oldLine = 1;
  let newLine = 1;
  let i = 0;
  while (i < ops.length) {
    const change = ops.findIndex((o, n) => n >= i && o.kind !== " ");
    if (change < 0) break;
    const start = Math.max(i, change - CONTEXT);
    let end = change;
    // Join changes that are close together into one hunk.
    for (let n = change; n < ops.length && n <= end + CONTEXT * 2; n++) if (ops[n]!.kind !== " ") end = n;
    const stop = Math.min(ops.length, end + CONTEXT + 1);
    oldLine += start - i;
    newLine += start - i;
    const hunk = ops.slice(start, stop);
    const oldCount = hunk.filter((o) => o.kind !== "+").length;
    const newCount = hunk.filter((o) => o.kind !== "-").length;
    out.push(`@@ -${oldLine},${oldCount} +${newLine},${newCount} @@`, ...hunk.map((o) => o.kind + o.line));
    oldLine += oldCount;
    newLine += newCount;
    i = stop;
  }
  return out.join("\n");
}

function lines(text: string): string[] {
  const list = text.replaceAll("\r\n", "\n").split("\n");
  if (list.at(-1) === "") list.pop();
  return list;
}

function compare(a: string[], b: string[]): Op[] {
  let head = 0;
  while (head < a.length && head < b.length && a[head] === b[head]) head++;
  let tail = 0;
  while (tail < a.length - head && tail < b.length - head && a[a.length - 1 - tail] === b[b.length - 1 - tail]) tail++;
  const same = (line: string): Op => ({ kind: " ", line });
  return [
    ...a.slice(0, head).map(same),
    ...myers(a.slice(head, a.length - tail), b.slice(head, b.length - tail)),
    ...a.slice(a.length - tail).map(same),
  ];
}

function myers(a: string[], b: string[]): Op[] {
  const max = a.length + b.length;
  const furthest = new Map<number, number>([[1, 0]]);
  const trace: Map<number, number>[] = [];
  const at = (m: Map<number, number>, k: number) => m.get(k) ?? -1;
  const down = (m: Map<number, number>, k: number, d: number) => k === -d || (k !== d && at(m, k - 1) < at(m, k + 1));

  search: for (let d = 0; d <= max; d++) {
    trace.push(new Map(furthest));
    for (let k = -d; k <= d; k += 2) {
      let x = down(furthest, k, d) ? at(furthest, k + 1) : at(furthest, k - 1) + 1;
      while (x < a.length && x - k < b.length && a[x] === b[x - k]) x++;
      furthest.set(k, x);
      if (x >= a.length && x - k >= b.length) break search;
    }
  }

  const ops: Op[] = [];
  let x = a.length;
  let y = b.length;
  for (let d = trace.length - 1; d >= 0 && (x > 0 || y > 0); d--) {
    const k = x - y;
    const previous = down(trace[d]!, k, d) ? k + 1 : k - 1;
    const px = d === 0 ? 0 : at(trace[d]!, previous);
    const py = d === 0 ? 0 : px - previous;
    while (x > px && y > py) ops.push({ kind: " ", line: a[(y--, --x)]! });
    if (d === 0) break;
    ops.push(x === px ? { kind: "+", line: b[--y]! } : { kind: "-", line: a[--x]! });
  }
  return ops.reverse();
}
