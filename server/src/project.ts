import { existsSync, mkdirSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";

/** Finds the Unity project from UNITY_PROJECT_PATH or by walking up from the working directory. */
export function findProject(env = process.env, cwd = process.cwd()): string {
  const isProject = (dir: string) => existsSync(join(dir, "ProjectSettings", "ProjectVersion.txt"));
  if (env.UNITY_PROJECT_PATH) {
    const dir = resolve(env.UNITY_PROJECT_PATH);
    if (!isProject(dir)) throw new Error(`UNITY_PROJECT_PATH (${dir}) is not a Unity project.`);
    return dir;
  }
  for (let dir = resolve(cwd); ; dir = dirname(dir)) {
    if (isProject(dir)) return dir;
    if (dirname(dir) === dir) break;
  }
  throw new Error("No Unity project found. Set UNITY_PROJECT_PATH to the folder that contains Assets and ProjectSettings.");
}

/** Folder shared by all agents and the Unity plugin. It ignores itself in git. */
export function stateDir(project: string): string {
  const dir = join(project, ".unity-mcp");
  mkdirSync(dir, { recursive: true });
  const ignore = join(dir, ".gitignore");
  if (!existsSync(ignore)) writeFileSync(ignore, "*\n");
  return dir;
}
