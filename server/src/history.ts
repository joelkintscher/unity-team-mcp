import { createHash } from "node:crypto";
import { constants, copyFileSync, existsSync, lstatSync, mkdirSync, readdirSync, readFileSync, rmdirSync, rmSync, writeFileSync } from "node:fs";
import { dirname, extname, join } from "node:path";
import { unifiedDiff } from "./diff.js";
import { EDITOR } from "./resources.js";

type Hashes = Record<string, string>;

interface TaskRecord {
  startedAt: number;
  endedAt?: number;
  before: Hashes;
  /** Set when the task ends. */
  after?: Hashes;
  /** Why nothing could be recorded. */
  skipped?: string;
}

export interface Change {
  file: string;
  change: "added" | "modified" | "deleted";
}

const MAX_BYTES = 200 * 1024 * 1024;
const TEXT = new Set([".cs", ".shader", ".hlsl", ".cginc", ".compute", ".json", ".asmdef", ".inputactions", ".uxml", ".uss", ".txt", ".md", ".xml", ".yaml"]);
const MAX_DIFF_BYTES = 400_000;

/**
 * Remembers the files a task may change, so that its changes can be reviewed and undone. This works because a task
 * locks its resources: whatever changes there while it runs is its own work. Only saved files are covered.
 */
export class History {
  constructor(
    private readonly project: string,
    private readonly dir: string,
  ) {}

  /** Records the state before a task starts. A task that is taken up again keeps its first record. */
  begin(task: string, resources: string[], now = Date.now()) {
    const paths = this.paths(resources);
    if (!paths.length) return;
    const previous = this.load(task);
    if (previous && !previous.skipped) {
      const untouched = !previous.after || same(previous.after, this.capture(resources));
      if (untouched) {
        delete previous.after;
        delete previous.endedAt;
        this.save(task, previous);
        return;
      }
    }
    rmSync(join(this.folder(task), "before"), { recursive: true, force: true });
    const files = this.files(paths);
    const bytes = files.reduce((sum, f) => sum + lstatSync(join(this.project, f)).size, 0);
    if (bytes > MAX_BYTES) {
      const skipped = `Its resources hold ${Math.round(bytes / 1024 / 1024)} MB, more than the limit of 200 MB. Use narrower resources.`;
      this.save(task, { startedAt: now, before: {}, skipped });
      return;
    }
    for (const f of files) copy(join(this.project, f), join(this.folder(task), "before", f));
    this.save(task, { startedAt: now, before: this.hash(files) });
  }

  /** The current state, for end(). Take it while the task still holds its locks. */
  stateFor(task: string, resources: string[]): Hashes | undefined {
    const record = this.load(task);
    return record && !record.skipped ? this.capture(resources) : undefined;
  }

  end(task: string, after: Hashes | undefined, now = Date.now()) {
    const record = this.load(task);
    if (!record || !after) return;
    record.after = after;
    record.endedAt = now;
    this.save(task, record);
  }

  /** What the task changed so far, or null if nothing was recorded. */
  changes(task: string, resources: string[]): Change[] | null {
    const record = this.load(task);
    if (!record || record.skipped) return null;
    return compare(record.before, record.after ?? this.capture(resources));
  }

  /** Why there is no record for this task. */
  missing(task: string): string {
    return (
      this.load(task)?.skipped ??
      "Nothing was recorded: the task has not started, or it has no files among its resources."
    );
  }

  /** Text changes of one file since the task started, or null for files that are not worth reading as text. */
  diff(task: string, file: string): string | null {
    if (!TEXT.has(extname(file).toLowerCase())) return null;
    const read = (path: string) => (existsSync(path) ? readFileSync(path) : Buffer.alloc(0));
    const before = read(join(this.folder(task), "before", file));
    const now = read(join(this.project, file));
    if (before.length + now.length > MAX_DIFF_BYTES) return "(too large to show)";
    return unifiedDiff(before.toString("utf8"), now.toString("utf8"));
  }

  /** Files of a finished task that someone changed afterwards; undoing the task would lose that work. */
  changedSince(task: string, resources: string[]): string[] {
    const record = this.load(task);
    if (!record?.after) return [];
    const later = compare(record.after, this.capture(resources));
    const own = new Set(compare(record.before, record.after).map((c) => c.file));
    return later.map((c) => c.file).filter((f) => own.has(f));
  }

  /**
   * Files that other tasks changed at the same time, by task. Agents may share a scene by locking different branches of
   * it, but on disk it is a single file and can only be restored as a whole.
   */
  shared(task: string, resources: string[], others: { id: string; resources: string[] }[]): Record<string, string[]> {
    const record = this.load(task);
    const own = new Set(this.changes(task, resources)?.map((c) => c.file));
    if (!record || !own.size) return {};
    const result: Record<string, string[]> = {};
    for (const other of others) {
      const theirs = this.load(other.id);
      if (!theirs || theirs.startedAt >= (record.endedAt ?? Infinity) || (theirs.endedAt ?? Infinity) <= record.startedAt) continue;
      const files = this.changes(other.id, other.resources)?.filter((c) => own.has(c.file)).map((c) => c.file);
      if (files?.length) result[other.id] = files;
    }
    return result;
  }

  /** Restores the files the task changed. The replaced versions are kept; returns the folder they are in. */
  undo(task: string, resources: string[], now = Date.now()): string {
    const changes = this.changes(task, resources) ?? [];
    const kept = join(this.folder(task), `undone-${now}`);
    const restore = (from: string) => {
      for (const { file } of changes) {
        const target = join(this.project, file);
        if (existsSync(join(from, file))) copy(join(from, file), target);
        else rmSync(target, { force: true });
      }
    };
    mkdirSync(kept, { recursive: true });
    for (const { file } of changes) {
      if (existsSync(join(this.project, file))) copy(join(this.project, file), join(kept, file));
    }
    try {
      restore(join(this.folder(task), "before"));
    } catch (e) {
      // For example a file that another program keeps open on Windows. Half undone would be worse than not at all.
      restore(kept);
      throw e;
    }
    for (const { file, change } of changes) if (change === "added") this.removeEmptyFolders(dirname(file));
    const record = this.load(task)!;
    record.after = this.capture(resources);
    record.endedAt = now;
    this.save(task, record);
    return kept;
  }

  /** Unity would keep folders the task created. Those from before still have their .meta file. */
  private removeEmptyFolders(folder: string) {
    const path = join(this.project, folder);
    if (!folder.includes("/") || existsSync(`${path}.meta`) || !existsSync(path) || readdirSync(path).length) return;
    rmdirSync(path);
    this.removeEmptyFolders(dirname(folder));
  }

  forget(task: string) {
    rmSync(this.folder(task), { recursive: true, force: true });
  }

  private capture(resources: string[]): Hashes {
    return this.hash(this.files(this.paths(resources)));
  }

  private folder(task: string): string {
    return join(this.dir, "history", task);
  }

  private load(task: string): TaskRecord | undefined {
    const file = join(this.folder(task), "record.json");
    return existsSync(file) ? JSON.parse(readFileSync(file, "utf8")) : undefined;
  }

  private save(task: string, record: TaskRecord) {
    mkdirSync(this.folder(task), { recursive: true });
    writeFileSync(join(this.folder(task), "record.json"), JSON.stringify(record));
  }

  /** Files and folders behind the resources, with the .meta files that belong to them. */
  private paths(resources: string[]): string[] {
    const files = resources.filter((r) => r.toLowerCase() !== EDITOR).map((r) => r.split("#")[0]!);
    return [...new Set(files.flatMap((f) => [f, `${f}.meta`]))];
  }

  private files(paths: string[]): string[] {
    const found = new Set<string>();
    const visit = (path: string) => {
      const info = lstatSync(join(this.project, path), { throwIfNoEntry: false });
      if (info?.isFile()) found.add(path);
      else if (info?.isDirectory()) for (const name of readdirSync(join(this.project, path))) visit(`${path}/${name}`);
    };
    paths.forEach(visit);
    return [...found].sort();
  }

  private hash(files: string[]): Hashes {
    return Object.fromEntries(
      files.map((f) => [f, createHash("sha1").update(readFileSync(join(this.project, f))).digest("base64url")]),
    );
  }
}

function compare(before: Hashes, after: Hashes): Change[] {
  return [...new Set([...Object.keys(before), ...Object.keys(after)])].sort().flatMap((file): Change[] => {
    if (!(file in before)) return [{ file, change: "added" }];
    if (!(file in after)) return [{ file, change: "deleted" }];
    return before[file] === after[file] ? [] : [{ file, change: "modified" }];
  });
}

const same = (a: Hashes, b: Hashes) => compare(a, b).length === 0;

function copy(from: string, to: string) {
  mkdirSync(dirname(to), { recursive: true });
  // Shares the data on file systems that can, instead of duplicating it.
  copyFileSync(from, to, constants.COPYFILE_FICLONE);
}
