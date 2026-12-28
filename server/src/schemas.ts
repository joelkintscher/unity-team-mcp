import { z } from "zod";

const vec3 = z.array(z.number()).length(3).describe("[x, y, z]");
const path = z
  .string()
  .min(1)
  .describe('Hierarchy path, e.g. "Level/Enemies/Orc". Append [n] for the n-th sibling with the same name, e.g. "Orc[2]".');
const transform = {
  position: vec3.optional().describe("Local position"),
  rotation: vec3.optional().describe("Local rotation in Euler degrees"),
  scale: vec3.optional().describe("Local scale"),
};

export const editOp = z.discriminatedUnion("op", [
  z.object({
    op: z.literal("create"),
    path: path.describe("Path of the new object; its parent must exist"),
    primitive: z.enum(["Cube", "Sphere", "Capsule", "Cylinder", "Plane", "Quad"]).optional(),
    prefab: z.string().optional().describe("Prefab asset to instantiate, e.g. Assets/Prefabs/Orc.prefab"),
    ...transform,
  }),
  z.object({ op: z.literal("delete"), path }),
  z.object({ op: z.literal("rename"), path, name: z.string().min(1) }),
  z.object({ op: z.literal("move"), path, parent: z.string().describe("New parent path, or empty for the scene root") }),
  z.object({ op: z.literal("transform"), path, ...transform }),
  z.object({
    op: z.literal("object"),
    path,
    active: z.boolean().optional(),
    tag: z.string().optional(),
    layer: z.string().optional().describe("Layer name"),
  }),
  z.object({ op: z.literal("add_component"), path, component: z.string() }),
  z.object({ op: z.literal("remove_component"), path, component: z.string() }),
  z.object({
    op: z.literal("set"),
    path,
    component: z.string(),
    values: z
      .record(z.string(), z.unknown())
      .describe(
        'Serialized properties to set, named as in unity_inspect, e.g. {"m_Mass": 2, "waypoints.Array.size": 3}. ' +
          'References: {"asset": "Assets/..."} or {"object": "hierarchy/path"} or null. Vectors and colors: arrays. Enums: names.',
      ),
  }),
  z.object({ op: z.literal("save_prefab"), path, asset: z.string().describe("Assets/... .prefab") }),
  z.object({ op: z.literal("save_scene"), asset: z.string().optional().describe("Required for a scene that was never saved") }),
]);
export type EditOp = z.infer<typeof editOp>;

const check = {
  object: path,
  component: z.string().optional().describe("Component type; omit to only test the object itself"),
  member: z
    .string()
    .optional()
    .describe('Field or property, private ones included; nested with dots, e.g. "position.y" or "stats.health"'),
  is: z
    .enum(["exists", "missing", "active", "inactive", "==", "!=", ">", ">=", "<", "<=", "contains"])
    .describe("exists/missing/active/inactive test the object; the others compare the member with value"),
  value: z.union([z.number(), z.string(), z.boolean()]).optional(),
  tolerance: z.number().optional().describe("For numeric == and !=; default 0.0001"),
};

const seconds = z.number().positive().max(120);
const key = z.string().describe('Input System key name, e.g. "w", "space", "leftArrow"');
const point = z.array(z.number()).length(2).describe("[x, y] from the bottom left, 0..1 of the game view");

export const playStep = z.discriminatedUnion("do", [
  z.object({ do: z.literal("wait"), seconds }),
  z.object({ do: z.literal("wait_until"), ...check, timeout: seconds.optional().describe("Default 10") }),
  z.object({ do: z.literal("assert"), ...check }),
  z.object({
    do: z.literal("hold"),
    keys: z.array(key).min(1),
    seconds: seconds.describe("How long the keys stay pressed; 0.1 is a tap"),
  }),
  z.object({ do: z.literal("mouse"), at: point, click: z.enum(["left", "right"]).optional() }),
  z.object({ do: z.literal("click_ui"), object: path.describe("uGUI element, e.g. Canvas/StartButton") }),
  z.object({ do: z.literal("screenshot"), label: z.string().optional() }),
  z.object({
    do: z.literal("monkey"),
    seconds,
    keys: z.array(key).min(1).describe("Keys to press at random"),
    seed: z.number().int().optional().describe("Same seed, same key sequence"),
  }),
]);
export type PlayStep = z.infer<typeof playStep>;
