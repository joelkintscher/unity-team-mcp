/**
 * Resources are what agents lock. They form a hierarchy:
 *   Assets/Scripts/Player                     a folder, covers everything below it
 *   Assets/Scenes/Main.unity                  a whole scene
 *   Assets/Scenes/Main.unity#Level/Enemies    one branch of a scene's hierarchy
 *   editor                                    the editor itself (play mode, compiling)
 */
export const EDITOR = "editor";

export function normalizeResource(input: string): string {
  const cleaned = input
    .trim()
    .replaceAll("\\", "/")
    .replace(/^\.\//, "")
    .replace(/\/{2,}/g, "/")
    // "Enemy" and "Enemy[0]" address the same object.
    .replace(/\[0\](?=\/|$)/g, "")
    .replace(/[/#]+$/, "");
  if (!cleaned) throw new Error("Resource must not be empty.");
  const file = cleaned.split("#")[0]!;
  if (/^(\/|[a-z]:)/i.test(file) || file.split("/").includes("..")) {
    throw new Error(`Resource "${input}" must be relative to the Unity project, e.g. "Assets/Scripts/Player".`);
  }
  return cleaned;
}

export function overlaps(a: string, b: string): boolean {
  // Unity projects usually live on case-insensitive file systems.
  const x = a.toLowerCase();
  const y = b.toLowerCase();
  return x === y || contains(x, y) || contains(y, x);
}

function contains(parent: string, child: string): boolean {
  const next = child[parent.length];
  return child.startsWith(parent) && (next === "/" || next === "#");
}

export function sceneObject(scene: string, path: string): string {
  return normalizeResource(`${scene || "(unsaved scene)"}#${path}`);
}
