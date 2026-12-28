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

const values = z.record(z.string(), z.unknown());

export const editOp = z.discriminatedUnion("op", [
  z.object({
    op: z.literal("create"),
    path: path.describe("Path of the new object; its parent must exist"),
    primitive: z.enum(["Cube", "Sphere", "Capsule", "Cylinder", "Plane", "Quad"]).optional(),
    prefab: z.string().optional().describe("Prefab asset to instantiate, e.g. Assets/Prefabs/Orc.prefab"),
    ...transform,
    components: z
      .record(z.string(), z.record(z.string(), z.unknown()))
      .optional()
      .describe('Components to add, with values as in "set", e.g. {"Rigidbody": {"m_Mass": 2}, "Player": {}}'),
  }),
  z.object({ op: z.literal("delete"), path }),
  z.object({ op: z.literal("rename"), path, name: z.string().min(1) }),
  z.object({ op: z.literal("move"), path, parent: z.string().optional().describe("New parent; omit to move to the top level") }),
  z.object({ op: z.literal("transform"), path, ...transform }),
  z.object({
    op: z.literal("object"),
    path,
    active: z.boolean().optional(),
    tag: z.string().optional(),
    layer: z.string().optional().describe("Layer name"),
  }),
  z.object({ op: z.literal("add_component"), path, component: z.string(), values: values.optional().describe("As in \"set\"") }),
  z.object({ op: z.literal("remove_component"), path, component: z.string() }),
  z.object({
    op: z.literal("set"),
    path,
    component: z.string(),
    values: values.describe(
      'Serialized properties to set, named as in unity_inspect, e.g. {"m_Mass": 2, "waypoints.Array.size": 3}. ' +
        'References: {"asset": "Assets/..."} or {"object": "hierarchy/path"} or null. Vectors and colors: arrays. Enums: names.',
    ),
  }),
  z.object({ op: z.literal("save_prefab"), path, asset: z.string().describe("Assets/... .prefab") }),
  z.object({ op: z.literal("save_scene"), asset: z.string().optional().describe("Required for a scene that was never saved") }),
]);
export type EditOp = z.infer<typeof editOp>;

const asset = z.string().describe("Path of the asset, e.g. Assets/Art/Stone.mat");

export const assetOp = z.discriminatedUnion("op", [
  z.object({
    op: z.literal("create_material"),
    asset,
    shader: z.string().optional().describe("Default: the standard lit shader of the project's render pipeline"),
    values: values.optional(),
  }),
  z.object({
    op: z.literal("create_asset"),
    asset,
    type: z.string().describe("ScriptableObject type, e.g. WeaponData"),
    values: values.optional(),
  }),
  z.object({
    op: z.literal("set"),
    asset,
    importer: z.boolean().optional().describe('Set import settings instead, e.g. {"textureType": "Sprite", "spriteImportMode": "Single"}'),
    values: values.describe(
      'Named as in unity_inspect. Materials take shader properties and keywords: {"_BaseColor": [1, 0, 0], "_BaseMap": {"asset": ' +
        '"Assets/a.png"}, "_EMISSION": true}; "color" and "mainTexture" work with every shader.',
    ),
  }),
  z.object({ op: z.literal("copy"), asset, to: z.string() }),
  z.object({ op: z.literal("move"), asset, to: z.string().describe("New path; also renames. References stay intact.") }),
  z.object({
    op: z.literal("delete"),
    asset,
    force: z.boolean().optional().describe("Delete even if other assets still use it"),
  }),
]);
export type AssetOp = z.infer<typeof assetOp>;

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
    do: z.literal("code"),
    code: z.string().max(100_000).describe(
      "C# statements as in unity_code, run in the game. The step reports what they return and fails if they throw or return false"),
  }),
  z.object({
    do: z.literal("monkey"),
    seconds,
    keys: z.array(key).min(1).describe("Keys to press at random"),
    seed: z.number().int().optional().describe("Same seed, same key sequence"),
  }),
]);
export type PlayStep = z.infer<typeof playStep>;
