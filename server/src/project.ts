import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { dirname, join, resolve } from "node:path";

const isProject = (dir: string) => existsSync(join(dir, "ProjectSettings", "ProjectVersion.txt"));

/**
 * Finds the Unity project from UNITY_PROJECT_PATH, by walking up from the working directory, or as the only one that is
 * open in Unity.
 */
export function findProject(env = process.env, cwd = process.cwd(), home = homedir()): string {
  if (env.UNITY_PROJECT_PATH) {
    const dir = resolve(env.UNITY_PROJECT_PATH);
    if (!isProject(dir)) throw new Error(`UNITY_PROJECT_PATH (${dir}) is not a Unity project.`);
    return dir;
  }
  for (let dir = resolve(cwd); ; dir = dirname(dir)) {
    if (isProject(dir)) return dir;
    if (dirname(dir) === dir) break;
  }
  const open = openProjects(home);
  if (open.length === 1) return open[0]!;
  throw new Error(
    open.length
      ? `Several projects are open in Unity: ${open.join(", ")}. Set UNITY_PROJECT_PATH to the one you mean.`
      : "No Unity project found. Open one that has the Unity MCP package, or set UNITY_PROJECT_PATH to the folder that contains Assets.",
  );
}

/** Every editor with the package leaves a note in the user's folder. One that crashed leaves it behind. */
function openProjects(home: string): string[] {
  const dir = join(home, ".unity-mcp", "editors");
  if (!existsSync(dir)) return [];
  return readdirSync(dir).flatMap((file) => {
    try {
      const { project } = JSON.parse(readFileSync(join(dir, file), "utf8"));
      return isProject(project) && isOpen(join(project, ".unity-mcp")) ? [resolve(project)] : [];
    } catch {
      return [];
    }
  });
}

/** Whether the editor that wrote bridge.json still runs. */
export function isOpen(dir: string): boolean {
  try {
    process.kill(JSON.parse(readFileSync(join(dir, "bridge.json"), "utf8")).pid, 0);
    return true;
  } catch (e) {
    // The process exists but belongs to someone else.
    return (e as NodeJS.ErrnoException).code === "EPERM";
  }
}

/** Folder shared by all agents and the Unity plugin. It ignores itself in git. */
export function stateDir(project: string): string {
  const dir = join(project, ".unity-mcp");
  mkdirSync(dir, { recursive: true });
  const ignore = join(dir, ".gitignore");
  if (!existsSync(ignore)) writeFileSync(ignore, "*\n");
  return dir;
}
